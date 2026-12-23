import Foundation

// Strumenti comuni alle prove sul Mac e a quelle nel simulatore.

var failures = 0

func check(_ condition: Bool, _ what: String) {
    print(condition ? "ok      \(what)" : "ERRORE  \(what)")
    if !condition { failures += 1 }
}

func finish() -> Never {
    print(failures == 0 ? "\nTutte le prove superate." : "\nProve fallite: \(failures)")
    exit(failures == 0 ? 0 : 1)
}

/// Collegamento come quello che arriva dal cavo. Letture bloccanti con un limite di 2 secondi.
func connect(to host: String, port: UInt16) -> Int32? {
    let descriptor = socket(AF_INET, SOCK_STREAM, 0)
    var limit = timeval(tv_sec: 2, tv_usec: 0), yes: Int32 = 1
    setsockopt(descriptor, SOL_SOCKET, SO_RCVTIMEO, &limit, socklen_t(MemoryLayout<timeval>.size))
    setsockopt(descriptor, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))
    var address = sockaddr_in()
    address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
    address.sin_family = sa_family_t(AF_INET)
    address.sin_port = port.bigEndian
    address.sin_addr.s_addr = inet_addr(host)
    let result = withUnsafePointer(to: &address) {
        $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
            Darwin.connect(descriptor, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
        }
    }
    if result == 0 { return descriptor }
    close(descriptor)
    return nil
}

/// Legge fino a `count` byte; meno se il server chiude o tace.
func read(_ descriptor: Int32, _ count: Int) -> [UInt8] {
    var data: [UInt8] = [], buffer = [UInt8](repeating: 0, count: count)
    while data.count < count {
        let received = recv(descriptor, &buffer, count - data.count, 0)
        if received <= 0 { break }
        data += buffer[..<received]
    }
    return data
}

func write(_ descriptor: Int32, _ data: [UInt8]) { _ = send(descriptor, data, data.count, 0) }

func onMain<T>(_ work: () -> T) -> T { DispatchQueue.main.sync(execute: work) }
