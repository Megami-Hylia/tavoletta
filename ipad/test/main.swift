import CoreGraphics
import Foundation

// Prove senza iPad: girano sul Mac di GitHub prima di compilare l'app.
// Uso: swiftc -swift-version 5 ipad/Protocol.swift ipad/Server.swift ipad/test/*.swift -o prove && ./prove protocollo/vettori.txt

func bytes(_ sample: PenSample) -> [UInt8] {
    var data: [UInt8] = []
    Wire.append(sample, to: &data)
    return data
}

func fails(_ data: [UInt8]) -> Bool {
    var data = data
    do { _ = try Wire.next(from: &data) } catch { return true }
    return false
}

// ---- protocollo

let text = try String(contentsOfFile: CommandLine.arguments[1], encoding: .utf8)
var vectors: [String: [UInt8]] = [:]
for line in text.split(whereSeparator: \.isNewline) where !line.hasPrefix("#") {
    let words = line.split(separator: " ")
    vectors[String(words[0])] = words.dropFirst().map { UInt8($0, radix: 16)! }
}
check(vectors.count == 7, "vettori: sette messaggi")
check(Wire.surface(CGSize(width: 1080, height: 810)) == vectors["superficie"], "vettori: superficie")
check(Wire.pong(0x0102030405060708) == vectors["pong"], "vettori: pong")
let pen = PenSample(phase: .move, x: 0.25, y: 0.75, pressure: 0.6, altitude: .pi / 6, azimuth: 1.5 * .pi, time: 1234567.890123)
check(bytes(pen) == vectors["penna"], "vettori: penna")
check(Wire.fingers(.move, CGPoint(x: 0.25, y: 0.75), CGPoint(x: 1, y: 0)) == vectors["dita"], "vettori: dita")
check(Wire.shortcut(.redo) == vectors["comando"], "vettori: comando")

var stream = vectors["ping"]! + vectors["area"]!
check(try Wire.next(from: &stream) == .ping(0x0102030405060708), "vettori: ping")
if case .area(let area)? = try Wire.next(from: &stream) {
    check(area.minX == 0 && abs(area.minY - 0.125) < 1e-4 && area.width == 1 && abs(area.height - 0.75) < 1e-4, "vettori: area")
} else {
    check(false, "vettori: area")
}
check(try stream.isEmpty && Wire.next(from: &stream) == nil, "flusso consumato per intero")

var early = Array(vectors["ping"]!.dropLast())
check(try Wire.next(from: &early) == nil && early.count == 11, "messaggio incompleto: si aspetta il resto")
check(fails([1, 3, 8, 0]) && fails([2, 3, 9, 0]) && fails([2, 2, 19, 0]) && fails([2, 0, 0, 0]), "messaggi non validi rifiutati")

// Azimut negativo (UIKit va da -180 a 180 gradi), valori fuori scala e non numerici.
var odd = pen
odd.azimuth = -.pi / 2
check(bytes(odd) == vectors["penna"], "azimut -90 gradi uguale a 270")
odd.x = -3; odd.y = 7; odd.pressure = .nan; odd.azimuth = .infinity
check(Array(bytes(odd)[5...10]) == [0, 0, 255, 255, 0, 0], "valori fuori scala limitati")

// ---- server, con un finto PC sulla stessa macchina

let port: UInt16 = 27901

func connect(to host: String = "127.0.0.1") -> Int32? { connect(to: host, port: port) }

func testServer() {
    let server = Server(port: port)
    var states: [Bool] = [], area = CGRect.zero
    onMain {
        server.onConnection = { states.append($0) }
        server.onArea = { area = $0 }
        server.surface = CGSize(width: 1080, height: 810)
        server.start()
    }

    guard let pc = connect() else { return check(false, "server: collegamento") }
    check(read(pc, 8) == vectors["superficie"], "server: si presenta con la superficie")
    write(pc, Array(vectors["ping"]!.prefix(5)))
    usleep(50_000)
    write(pc, Array(vectors["ping"]!.dropFirst(5)) + vectors["area"]!)
    check(read(pc, 12) == vectors["pong"], "server: risponde a un ping arrivato in due pezzi")
    usleep(50_000)
    check(onMain { area.width == 1 && states == [true] }, "server: area attiva e stato ricevuti")
    onMain { server.send(bytes(pen)) }
    check(read(pc, 23) == vectors["penna"], "server: campione della penna")
    onMain { server.surface = CGSize(width: 810, height: 1080) }
    check(read(pc, 8) == Wire.surface(CGSize(width: 810, height: 1080)), "server: nuova superficie")

    let other = connect()!
    check(read(other, 8).count == 8 && read(pc, 1).isEmpty, "server: il nuovo PC sostituisce il vecchio")
    write(other, [9, 9, 9, 9])
    check(read(other, 1).isEmpty, "server: chiude dopo un messaggio non valido")

    let last = connect()!
    _ = read(last, 8)
    onMain { server.stop() }        // app in secondo piano
    check(read(last, 1).isEmpty, "server: in secondo piano chiude il collegamento")
    usleep(50_000)
    check(connect() == nil, "server: in secondo piano non accetta")
    onMain { server.stop(); server.start() }
    let back = connect()
    check(back != nil && read(back!, 8).count == 8, "server: riattivato in primo piano")

    // Porta occupata: riprova da solo finché si libera.
    let second = Server(port: port)
    onMain { second.surface = CGSize(width: 1, height: 1); second.start() }
    onMain { server.stop() }
    sleep(1)
    let waited = connect()
    check(waited != nil && read(waited!, 8) == Wire.surface(CGSize(width: 1, height: 1)), "server: aspetta che la porta si liberi")

    if let address = Host.current().addresses.first(where: { $0.contains(".") && !$0.hasPrefix("127.") }) {
        check(connect(to: address) == nil, "server: irraggiungibile dalla rete")
    } else {
        print("--      server: nessun indirizzo di rete, prova saltata")
    }

    let times = (0 ..< 200).map { _ -> Double in
        let start = DispatchTime.now().uptimeNanoseconds
        write(waited!, vectors["ping"]!)
        _ = read(waited!, 12)
        return Double(DispatchTime.now().uptimeNanoseconds - start) / 1e6
    }.sorted()
    print(String(format: "        ping dentro questo Mac: mediana %.3f ms, 95° percentile %.3f ms", times[99], times[189]))
}

Thread.detachNewThread {
    testServer()
    finish()
}
dispatchMain()
