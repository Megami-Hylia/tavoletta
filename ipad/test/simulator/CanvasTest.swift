import UIKit

// App di prova per il simulatore: tocchi finti sulla tela vera, letti dall'altro capo del collegamento.
// Il simulatore non ha la Pencil, quindi è l'unico modo di provare questa parte senza un iPad.

final class FakeTouch: UITouch {
    private let kind: UITouch.TouchType
    private let strength: CGFloat
    var point: CGPoint
    var time: TimeInterval
    var radius: CGFloat = 20

    init(_ x: CGFloat, _ y: CGFloat, force: CGFloat = 2, type: UITouch.TouchType = .pencil, time: TimeInterval = 1234567.890123) {
        kind = type
        self.time = time
        point = CGPoint(x: x, y: y)
        strength = force
        super.init()
    }

    override var type: UITouch.TouchType { kind }
    override var force: CGFloat { strength }
    override var maximumPossibleForce: CGFloat { 4 }
    override var altitudeAngle: CGFloat { .pi / 6 }
    override var timestamp: TimeInterval { time }
    override var majorRadius: CGFloat { radius }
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
                let rest = read(pc, 3)
                received.append(first + rest + read(pc, Int(rest[1])))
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
        check(sample == [[2, 2, 19, 0, 1, 0, 0x40, 0xFF, 0xBF, 0x99, 0x99, 0x55, 0x55, 0, 0xC0, 0xCB, 4, 0xFB, 0x71, 0x1F, 1, 0, 0]],
              "posizione, pressione, angoli e istante \(sample)")

        let palm = FakeTouch(500, 500, type: .direct)
        check([UITouch.Phase.began, .moved, .ended, .cancelled].allSatisfy { messages($0, [palm]).isEmpty }, "dita e palmo ignorati")
        check(phases(messages(.moved, pencil(4), others: [palm])) == [1, 1, 1, 1], "palmo appoggiato mentre la penna disegna")

        // ---- gesti: ogni prova usa un'ora diversa, lontana dalla precedente
        var clock: TimeInterval = 2_000_000

        func finger(_ x: CGFloat, _ y: CGFloat, after: TimeInterval = 0) -> FakeTouch { FakeTouch(x, y, type: .direct, time: clock + after) }
        /// Manda i tocchi e restituisce tipo e primo byte dei messaggi arrivati.
        func gesture(_ phase: UITouch.Phase, _ touches: [FakeTouch], at time: TimeInterval) -> [[UInt8]] {
            touches.forEach { $0.time = clock + time }
            return messages(phase, [], main: touches[0], others: Array(touches.dropFirst())).map { [$0[1], $0[4]] }
        }
        func tap(_ count: Int, lasting: TimeInterval = 0.1, radius: CGFloat = 20) -> [[UInt8]] {
            clock += 10
            let fingers = (0 ..< count).map { finger(CGFloat($0) * 150 + 300, 400) }
            fingers.forEach { $0.radius = radius }
            return gesture(.began, fingers, at: 0) + gesture(.ended, fingers, at: lasting)
        }
        check(tap(2) == [[7, 1]], "tocco con due dita: annulla")
        check(tap(3) == [[7, 2]], "tocco con tre dita: ripeti")
        check(tap(1).isEmpty && tap(4).isEmpty, "uno o quattro dita: niente")
        check(tap(2, lasting: 0.6).isEmpty, "due dita appoggiate a lungo: niente")
        check(tap(2, radius: 60).isEmpty, "contatti larghi come un palmo: niente")

        clock += 10
        var a = finger(300, 400), b = finger(500, 400)
        check(gesture(.began, [a, b], at: 0).isEmpty, "due dita appena appoggiate: ancora niente")
        a.point.x = 303
        check(gesture(.moved, [a], at: 0.05).isEmpty, "tremolio: niente")
        a.point.x = 270; b.point.x = 540
        let start = messages(.moved, [], main: a, others: [b])
        check(start == [Wire.fingers(.down, CGPoint(x: 0.25, y: 400.0 / 810), CGPoint(x: 0.5, y: 400.0 / 810))], "due dita che si muovono: giù \(start)")
        check(gesture(.moved, [b], at: 0.1) == [[6, 1]], "movimento con un solo dito in moto")
        check(gesture(.ended, [a], at: 0.2) == [[6, 2]], "il primo dito che si alza chiude il gesto")
        check(gesture(.moved, [b], at: 0.2).isEmpty && gesture(.ended, [b], at: 0.25).isEmpty, "dopo il gesto non parte annulla")

        clock += 10
        a = finger(300, 400); b = finger(500, 400)
        _ = gesture(.began, [a, b], at: 0)
        a.point.x = 200
        _ = gesture(.moved, [a], at: 0.05)
        let pen = FakeTouch(600, 600, time: clock + 0.1)
        check(messages(.began, [pen]).map { [$0[1], $0[4]] } == [[6, 2], [2, 0]], "la penna interrompe il gesto")
        check(gesture(.moved, [a], at: 0.15).isEmpty, "gesto interrotto: resta fermo")
        _ = gesture(.ended, [a, b], at: 0.2)
        _ = messages(.ended, [pen])

        clock += 0.3
        let near = [finger(300, 400), finger(450, 400)]
        check(gesture(.began, near, at: 0).isEmpty && gesture(.ended, near, at: 0.1).isEmpty, "tocco subito dopo la penna: niente")

        clock += 10
        let resting = finger(300, 400), late = finger(500, 400)
        check(gesture(.began, [resting], at: 0).isEmpty && gesture(.began, [late], at: 0.25).isEmpty, "secondo dito in ritardo")
        late.point.x = 700
        check(gesture(.moved, [late], at: 0.3).isEmpty && gesture(.ended, [resting, late], at: 0.35).isEmpty, "un appoggio e un dito non sono un gesto")

        clock += 10
        a = finger(300, 400); b = finger(500, 400)
        _ = gesture(.began, [a, b], at: 0)
        a.point.x = 200
        _ = gesture(.moved, [a], at: 0.05)
        check(gesture(.cancelled, [a, b], at: 0.1) == [[6, 2]], "gesto annullato da iPadOS: su")
        finish()
    }
}
