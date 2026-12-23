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

/// Raccoglie la Pencil e i gesti delle dita e li manda al PC.
final class CanvasView: UIView {
    private let server: Server
    private var outgoing: [UInt8] = []
    private lazy var gestures = FingerGestures(view: self, server: server)

    // Senza questo iPadOS può prendersi i tocchi a tre dita per i suoi gesti di annulla, copia e incolla.
    override var editingInteractionConfiguration: UIEditingInteractionConfiguration { .none }

    init(server: Server) {
        self.server = server
        super.init(frame: .zero)
        // Con un solo tocco ammesso il palmo appoggiato per primo bloccherebbe la penna.
        isMultipleTouchEnabled = true
    }

    required init?(coder: NSCoder) { fatalError("non usato") }

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        gestures.began(touches)     // prima: se arriva la penna le dita devono già essere alzate
        send(touches, event, first: .down, last: .move)
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .move, last: .move)
        gestures.moved(touches)
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .move, last: .up)
        gestures.ended(touches)
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        send(touches, event, first: .move, last: .up)
        gestures.cancelled(touches)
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

/// Riconosce i gesti: due dita che si muovono spostano e ingrandiscono, un tocco con due dita annulla, con tre ripete.
/// Il palmo non deve far partire niente, quindi nel dubbio il gesto è scartato finché non si alzano tutte le dita.
final class FingerGestures {
    // Valori scelti senza un iPad vero: se il palmo fa scattare i gesti, o un gesto non parte, si correggono qui.
    private static let together: TimeInterval = 0.15, tapLimit: TimeInterval = 0.3, afterPencil: TimeInterval = 0.5
    private static let slop: CGFloat = 10, palmRadius: CGFloat = 45

    private unowned let view: UIView
    private let server: Server
    private var starts: [UITouch: CGPoint] = [:]
    private var pair: [UITouch] = []
    private var firstDown: TimeInterval = 0, pencilUp: TimeInterval = -1
    private var most = 0
    private var pencilDown = false, discarded = false, moving = false

    init(view: UIView, server: Server) {
        self.view = view
        self.server = server
    }

    func began(_ touches: Set<UITouch>) {
        if touches.contains(where: { $0.type == .pencil }) {
            pencilDown = true
            discard()
        }
        for touch in touches where touch.type == .direct {
            if starts.isEmpty {
                firstDown = touch.timestamp
                most = 0
                pair = []
                discarded = pencilDown || touch.timestamp - pencilUp < Self.afterPencil
            }
            starts[touch] = touch.preciseLocation(in: view)
            most = max(most, starts.count)
            pair.append(touch)
            if touch.timestamp - firstDown > Self.together || moving { discard() }
        }
        checkPalm(touches)
    }

    func moved(_ touches: Set<UITouch>) {
        checkPalm(touches)
        guard !discarded, touches.contains(where: { $0.type == .direct }) else { return }
        if moving { return send(.move) }
        guard starts.contains(where: { distance($0.key.preciseLocation(in: view), $0.value) > Self.slop }) else { return }
        // Un dito solo può aspettare il secondo solo da fermo; tre dita che si muovono non sono un gesto.
        guard starts.count == 2 else { return discard() }
        moving = true
        send(.down)
    }

    func ended(_ touches: Set<UITouch>) {
        lift(touches)
        guard starts.isEmpty, most > 0 else { return }
        let end = touches.map(\.timestamp).max() ?? 0
        if !discarded, end - firstDown < Self.tapLimit {
            if most == 2 { server.send(Wire.shortcut(.undo)) }
            if most == 3 { server.send(Wire.shortcut(.redo)) }
        }
        most = 0
    }

    func cancelled(_ touches: Set<UITouch>) {
        if touches.contains(where: { starts[$0] != nil }) { discard() }
        lift(touches)
        if starts.isEmpty { most = 0 }
    }

    private func lift(_ touches: Set<UITouch>) {
        for touch in touches {
            if touch.type == .pencil {
                pencilDown = false
                pencilUp = touch.timestamp
            }
            // Il movimento finisce con il primo dito che si alza.
            if starts[touch] != nil, moving { discard() }
            starts[touch] = nil
        }
    }

    private func checkPalm(_ touches: Set<UITouch>) {
        if touches.contains(where: { $0.type == .direct && $0.majorRadius > Self.palmRadius }) { discard() }
    }

    private func discard() {
        if moving { send(.up) }
        moving = false
        discarded = true
    }

    private func send(_ phase: PenPhase) {
        let size = view.bounds.size
        guard pair.count >= 2, size.width > 0, size.height > 0 else { return }
        let points = pair.prefix(2).map { touch -> CGPoint in
            let point = touch.preciseLocation(in: view)
            return CGPoint(x: point.x / size.width, y: point.y / size.height)
        }
        server.send(Wire.fingers(phase, points[0], points[1]))
    }

    private func distance(_ a: CGPoint, _ b: CGPoint) -> CGFloat { hypot(a.x - b.x, a.y - b.y) }
}
