import CoreGraphics
import Foundation

// Formato descritto in protocollo/PROTOCOLLO.md; l'altra metà è in windows/app/Protocol.cs.

enum PenPhase: UInt8 { case down = 0, move = 1, up = 2 }

enum Shortcut: UInt8 { case undo = 1, redo = 2 }

/// Posizione e pressione 0-1, angoli in radianti come li dà UIKit, istante in secondi dall'avvio dell'iPad.
struct PenSample {
    var phase: PenPhase
    var x, y, pressure, altitude, azimuth: Double
    var time: TimeInterval
}

/// Ciò che il PC può mandare all'iPad. L'area è in frazioni della superficie.
enum Command: Equatable {
    case ping(UInt64)
    case area(CGRect)
}

struct ProtocolError: Error {}

enum Wire {
    static let port: UInt16 = 27900
    private static let version: UInt8 = 2
    private static let headerSize = 4

    static func surface(_ size: CGSize) -> [UInt8] {
        var data = header(type: 1, length: 4)
        append(UInt16(clamping: Int(size.width.rounded())), to: &data)
        append(UInt16(clamping: Int(size.height.rounded())), to: &data)
        return data
    }

    static func pong(_ token: UInt64) -> [UInt8] {
        var data = header(type: 4, length: 8)
        append(token, to: &data)
        return data
    }

    /// Due dita, posizioni 0-1.
    static func fingers(_ phase: PenPhase, _ first: CGPoint, _ second: CGPoint) -> [UInt8] {
        var data = header(type: 6, length: 9)
        data.append(phase.rawValue)
        for value in [first.x, first.y, second.x, second.y] { append(unit(value), to: &data) }
        return data
    }

    static func shortcut(_ shortcut: Shortcut) -> [UInt8] {
        header(type: 7, length: 1) + [shortcut.rawValue]
    }

    static func append(_ sample: PenSample, to data: inout [UInt8]) {
        data += header(type: 2, length: 19)
        data.append(sample.phase.rawValue)
        append(unit(sample.x), to: &data)
        append(unit(sample.y), to: &data)
        append(unit(sample.pressure), to: &data)
        append(unit(sample.altitude / (.pi / 2)), to: &data)
        // 65536 unità per giro: il troncamento a 16 bit riporta da solo qualunque angolo, anche negativo, tra 0 e 360 gradi.
        let turns = sample.azimuth.isFinite ? sample.azimuth / (2 * .pi) : 0
        append(UInt16(truncatingIfNeeded: Int((turns * 65536).rounded())), to: &data)
        append(UInt64((sample.time * 1_000_000).rounded()), to: &data)
    }

    /// Toglie da `data` il primo comando completo. Nil se non è ancora arrivato tutto.
    static func next(from data: inout [UInt8]) throws -> Command? {
        guard data.count >= headerSize else { return nil }
        let length = Int(data[2]) | Int(data[3]) << 8
        guard data[0] == version, data[1] == 3 || data[1] == 5, length == 8 else { throw ProtocolError() }
        guard data.count >= headerSize + length else { return nil }
        let payload = Array(data[headerSize ..< headerSize + length])
        let type = data[1]
        data.removeFirst(headerSize + length)
        if type == 3 {
            return .ping(payload.reversed().reduce(0) { $0 << 8 | UInt64($1) })
        }
        let values = stride(from: 0, to: 8, by: 2).map { Double(Int(payload[$0]) | Int(payload[$0 + 1]) << 8) / 65535 }
        return .area(CGRect(x: values[0], y: values[1], width: values[2], height: values[3]))
    }

    private static func header(type: UInt8, length: UInt16) -> [UInt8] {
        var data = [version, type]
        append(length, to: &data)
        return data
    }

    private static func append<T: FixedWidthInteger>(_ value: T, to data: inout [UInt8]) {
        withUnsafeBytes(of: value.littleEndian) { data.append(contentsOf: $0) }
    }

    /// 0-1 su 16 bit. Il confronto scarta anche i valori non numerici, che altrimenti farebbero chiudere l'app.
    private static func unit(_ value: Double) -> UInt16 {
        value > 0 ? UInt16((min(value, 1) * 65535).rounded()) : 0
    }
}
