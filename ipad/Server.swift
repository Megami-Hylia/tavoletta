import CoreGraphics
import Foundation

/// Server TCP raggiungibile solo dall'interno dell'iPad: il PC ci arriva attraverso il cavo.
/// Vive tutto sul thread principale, lo stesso che riceve i tocchi: un campione parte appena UIKit lo consegna.
final class Server {
    var onConnection: ((Bool) -> Void)?
    var onArea: ((CGRect) -> Void)?

    /// Area di disegno in punti.
    var surface = CGSize.zero {
        didSet { if surface != oldValue { sendSurface() } }
    }

    private let port: UInt16
    private var wanted = false
    private var listener: DispatchSourceRead?
    private var client: DispatchSourceRead?
    private var clientSocket: Int32 = -1
    private var incoming: [UInt8] = []

    init(port: UInt16 = Wire.port) {
        self.port = port
    }

    /// Da chiamare a ogni ritorno in primo piano: iPadOS può chiudere i socket di un'app sospesa senza avvisare.
    func start() {
        wanted = true
        guard listener == nil else { return }
        guard let descriptor = openListener() else {
            // La porta può restare occupata per un attimo dal server precedente.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { [weak self] in
                if self?.wanted == true { self?.start() }
            }
            return
        }
        let source = DispatchSource.makeReadSource(fileDescriptor: descriptor, queue: .main)
        source.setEventHandler { [weak self] in self?.accept(from: descriptor) }
        source.setCancelHandler { close(descriptor) }
        source.resume()
        listener = source
    }

    func stop() {
        wanted = false
        disconnect()
        listener?.cancel()
        listener = nil
    }

    func send(_ data: [UInt8]) {
        guard client != nil else { return }
        // Una scrittura parziale vuol dire che il PC non legge da molti secondi: meglio ricollegarsi che perdere un "su".
        if Darwin.send(clientSocket, data, data.count, 0) != data.count { disconnect() }
    }

    private func sendSurface() {
        if surface.width >= 1, surface.height >= 1 { send(Wire.surface(surface)) }
    }

    private func openListener() -> Int32? {
        let descriptor = socket(AF_INET, SOCK_STREAM, 0)
        guard descriptor >= 0 else { return nil }
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = port.bigEndian
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        enable(SO_REUSEADDR, SOL_SOCKET, on: descriptor)
        let bound = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(descriptor, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bound == 0, listen(descriptor, 1) == 0, fcntl(descriptor, F_SETFL, O_NONBLOCK) == 0 else {
            close(descriptor)
            return nil
        }
        return descriptor
    }

    private func accept(from descriptor: Int32) {
        let accepted = Darwin.accept(descriptor, nil, nil)
        guard accepted >= 0 else { return }
        disconnect()    // un solo PC: il nuovo collegamento sostituisce quello di prima, magari rimasto appeso
        enable(TCP_NODELAY, IPPROTO_TCP, on: accepted)
        enable(SO_NOSIGPIPE, SOL_SOCKET, on: accepted)
        _ = fcntl(accepted, F_SETFL, O_NONBLOCK)
        let source = DispatchSource.makeReadSource(fileDescriptor: accepted, queue: .main)
        source.setEventHandler { [weak self] in self?.receive() }
        source.setCancelHandler { close(accepted) }
        clientSocket = accepted
        client = source
        source.resume()
        onConnection?(true)
        sendSurface()
    }

    private func receive() {
        var buffer = [UInt8](repeating: 0, count: 1024)
        let count = recv(clientSocket, &buffer, buffer.count, 0)
        guard count > 0 else {
            if count == 0 || (errno != EAGAIN && errno != EINTR) { disconnect() }
            return
        }
        incoming += buffer[..<count]
        do {
            while let command = try Wire.next(from: &incoming) {
                switch command {
                case .ping(let token): send(Wire.pong(token))
                case .area(let area): onArea?(area)
                }
            }
        } catch {
            disconnect()
        }
    }

    private func disconnect() {
        guard let source = client else { return }
        client = nil
        clientSocket = -1
        incoming = []
        source.cancel()
        onConnection?(false)
    }

    private func enable(_ option: Int32, _ level: Int32, on descriptor: Int32) {
        var yes: Int32 = 1
        setsockopt(descriptor, level, option, &yes, socklen_t(MemoryLayout<Int32>.size))
    }
}
