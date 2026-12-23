import UIKit

final class CanvasController: UIViewController {
    private let server: Server
    private let status = UILabel()
    private let outline = UIView()
    private var area = CGRect.zero
    private var lowLatency: Any?

    init(server: Server) {
        self.server = server
        super.init(nibName: nil, bundle: nil)
    }

    required init?(coder: NSCoder) { fatalError("non usato") }

    override var prefersStatusBarHidden: Bool { true }
    override var preferredScreenEdgesDeferringSystemGestures: UIRectEdge { .all }
    override var supportedInterfaceOrientations: UIInterfaceOrientationMask { .landscape }

    override func loadView() {
        view = CanvasView(server: server)
    }

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = UIColor(white: 0.07, alpha: 1)

        outline.isUserInteractionEnabled = false
        outline.layer.borderColor = UIColor(white: 0.3, alpha: 1).cgColor
        outline.layer.borderWidth = 1
        view.addSubview(outline)

        status.font = .preferredFont(forTextStyle: .caption1)
        status.translatesAutoresizingMaskIntoConstraints = false
        view.addSubview(status)
        NSLayoutConstraint.activate([
            status.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor, constant: 8),
            status.leadingAnchor.constraint(equalTo: view.safeAreaLayoutGuide.leadingAnchor, constant: 12)
        ])

        server.onConnection = { [weak self] in self?.show(connected: $0) }
        server.onArea = { [weak self] in
            self?.area = $0
            self?.view.setNeedsLayout()
        }
        show(connected: false)

        if #available(iOS 18.0, *) {
            // Chiede a iPadOS di consegnare la Pencil anche a metà fotogramma, senza aspettare il successivo.
            let link = UIUpdateLink(view: view)
            link.wantsLowLatencyEventDispatch = true
            link.isEnabled = true
            lowLatency = link
        }
    }

    override func viewDidLayoutSubviews() {
        super.viewDidLayoutSubviews()
        let size = view.bounds.size
        server.surface = size
        outline.frame = CGRect(x: area.minX * size.width, y: area.minY * size.height,
                               width: area.width * size.width, height: area.height * size.height)
    }

    private func show(connected: Bool) {
        // Cerchio pieno o vuoto: lo stato si capisce anche senza distinguere i colori.
        status.text = connected ? "● Collegato al PC" : "○ In attesa del PC"
        status.textColor = connected ? .systemGreen : .lightGray
        outline.isHidden = !connected
    }
}

/// Raccoglie la Pencil e la manda al PC. Dita e palmo arrivano qui ma vengono ignorati.
final class CanvasView: UIView {
    private let server: Server
    private var outgoing: [UInt8] = []

    init(server: Server) {
        self.server = server
        super.init(frame: .zero)
        // Con un solo tocco ammesso il palmo appoggiato per primo bloccherebbe la penna.
        isMultipleTouchEnabled = true
    }

    required init?(coder: NSCoder) { fatalError("non usato") }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .down, last: .move)
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .move, last: .move)
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .move, last: .up)
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .move, last: .up)
    }

    private func send(_ touches: Set<UITouch>, _ event: UIEvent?, first: PenPhase, last: PenPhase) {
        guard let pencil = touches.first(where: { $0.type == .pencil }), bounds.width > 0, bounds.height > 0 else { return }
        // UIKit chiama 60 volte al secondo ma la Pencil campiona a 240: qui ci sono tutti i campioni, dal più vecchio.
        var samples = event?.coalescedTouches(for: pencil) ?? []
        if samples.isEmpty { samples = [pencil] }

        outgoing.removeAll(keepingCapacity: true)
        for (index, touch) in samples.enumerated() {
            let position = touch.preciseLocation(in: self)
            Wire.append(PenSample(
                phase: first == .down && index == 0 ? .down : last == .up && index == samples.count - 1 ? .up : .move,
                x: position.x / bounds.width,
                y: position.y / bounds.height,
                pressure: touch.force / touch.maximumPossibleForce,
                altitude: touch.altitudeAngle,
                azimuth: touch.azimuthAngle(in: self),
                time: touch.timestamp), to: &outgoing)
        }
        server.send(outgoing)
    }
}
