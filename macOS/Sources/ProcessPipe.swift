import Foundation
import Darwin

/// Pipe() can return invalid handles when the descriptor table is exhausted.
/// Check allocation before passing descriptors to Foundation's process launcher,
/// which otherwise raises an Objective-C exception (not a catchable Swift Error).
struct ProcessPipe {
    let fileHandleForReading: FileHandle
    let fileHandleForWriting: FileHandle

    init() throws {
        var descriptors: [Int32] = [-1, -1]
        guard Darwin.pipe(&descriptors) == 0 else {
            throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno))
        }
        for descriptor in descriptors {
            guard fcntl(descriptor, F_SETFD, FD_CLOEXEC) != -1 else {
                let failure = errno
                Darwin.close(descriptors[0]); Darwin.close(descriptors[1])
                throw NSError(domain: NSPOSIXErrorDomain, code: Int(failure))
            }
        }
        fileHandleForReading = FileHandle(fileDescriptor: descriptors[0], closeOnDealloc: true)
        fileHandleForWriting = FileHandle(fileDescriptor: descriptors[1], closeOnDealloc: true)
    }

    func close() {
        try? fileHandleForReading.close()
        try? fileHandleForWriting.close()
    }

    static func nullInput() throws -> FileHandle {
        let descriptor = Darwin.open("/dev/null", O_RDONLY | O_CLOEXEC)
        guard descriptor >= 0 else { throw NSError(domain: NSPOSIXErrorDomain, code: Int(errno)) }
        return FileHandle(fileDescriptor: descriptor, closeOnDealloc: true)
    }
}
