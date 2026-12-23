import UIKit

// App di prova per il simulatore: tocchi finti sulla tela vera, letti dall'altro capo del collegamento.
// Il simulatore non ha la Pencil, quindi è l'unico modo di provare questa parte senza un iPad.

final class FakeTouch: UITouch {
    private let kind: UITouch.TouchType
    private let point: CGPoint
    private let strength: CGFloat

    init(_ x: CGFloat, _ y: CGFloat, force: CGFloat = 2, type: UITouch.TouchType = .pencil) {
        kind = type
        point = CGPoint(x: x, y: y)
        strength = force
        super.init()
    }

    override var type: UITouch.TouchType { kind }
    override var force: CGFloat { strength }
    override var maximumPossibleForce: CGFloat { 4 }
    override var altitudeAngle: CGFloat { .pi / 6 }
    override var timestamp: TimeInterval { 1234567.890123 }
    override func preciseLocation(in view: UIView?) -> CGPoint { point }
    override func azimuthAngle(in view: UIView?) -> CGFloat { -.pi / 2 }
}

final class FakeEvent: UIEvent {
    private let samples: [UITouch]

    init(_ samples: [UITouch]) {
        self.samples = samples
        super.init()
    }

    override func coalescedTouches(for touch: UITouch) -> [UITouch]? { samples }
}

@main
final class TestDelegate: UIResponder, UIApplicationDelegate {
    private let server = Server(port: 27902)

    func application(_ application: UIApplication, didFinishLaunchingWithOptions options: [UIApplication.LaunchOptionsKey: Any]?) -> Bool {
        server.start()
        // Il server accetta sul thread principale: il collegamento parte da un altro thread, poi le prove tornano qui.
        Thread.detachNewThread {
            let pc = connect(to: "127.0.0.1", port: 27902)
            usleep(200_000)
            DispatchQueue.main.async { self.test(pc) }
        }
        return true
    }

    private func test(_ pc: Int32?) {
        guard let pc = pc else {
            check(false, "collegamento")
            finish()
        }
        let canvas = CanvasView(server: server)
        canvas.frame = CGRect(x: 0, y: 0, width: 1080, height: 810)
        check(canvas.isMultipleTouchEnabled, "più tocchi ammessi")

        /// Esegue un evento e restituisce i messaggi arrivati al PC.
        func messages(_ phase: UITouch.Phase, _ samples: [UITouch], main: UITouch? = nil, others: [UITouch] = []) -> [[UInt8]] {
            let touches = Set([main ?? samples.last!] + others), event = FakeEvent(samples)
            switch phase {
            case .began: canvas.touchesBegan(touches, with: event)
            case .moved: canvas.touchesMoved(touches, with: event)
            case .ended: canvas.touchesEnded(touches, with: event)
            default: canvas.touchesCancelled(touches, with: event)
            }
            server.send([0])    // segnalino: nessun messaggio comincia con 0
            var received: [[UInt8]] = []
            while true {
                let first = read(pc, 1)
                if first.isEmpty || first == [0] { return received }
                received.append(first + read(pc, 22))
            }
        }
        func phases(_ messages: [[UInt8]]) -> [UInt8] { messages.map { $0[4] } }
        func pencil(_ count: Int) -> [UITouch] { (0 ..< count).map { FakeTouch(CGFloat($0) * 100, 405) } }

        check(phases(messages(.began, pencil(4))) == [0, 1, 1, 1], "inizio: il primo campione è giù, gli altri movimenti")
        check(phases(messages(.began, pencil(1))) == [0], "inizio con un solo campione")
        check(phases(messages(.moved, pencil(4))) == [1, 1, 1, 1], "movimento: tutti i campioni riuniti da UIKit")
        check(phases(messages(.ended, pencil(3))) == [1, 1, 2], "fine: l'ultimo campione è su")
        check(phases(messages(.ended, pencil(1))) == [2], "fine con un solo campione")
        check(phases(messages(.cancelled, pencil(2))) == [1, 2], "tocco annullato: su")
        check(phases(messages(.ended, [], main: FakeTouch(1, 1))) == [2], "senza campioni riuniti vale il tocco stesso")

        // Gli stessi valori del vettore comune: pressione 0,6, altitudine 30 gradi, azimut -90 cioè 270.
        let sample = messages(.moved, [FakeTouch(270, 607.5, force: 2.4)])
        check(sample == [[1, 2, 19, 0, 1, 0, 0x40, 0xFF, 0xBF, 0x99, 0x99, 0x55, 0x55, 0, 0xC0, 0xCB, 4, 0xFB, 0x71, 0x1F, 1, 0, 0]],
              "posizione, pressione, angoli e istante \(sample)")

        let palm = FakeTouch(500, 500, type: .direct)
        check([UITouch.Phase.began, .moved, .ended, .cancelled].allSatisfy { messages($0, [palm]).isEmpty }, "dita e palmo ignorati")
        check(phases(messages(.moved, pencil(4), others: [palm])) == [1, 1, 1, 1], "palmo appoggiato mentre la penna disegna")
        finish()
    }
}
