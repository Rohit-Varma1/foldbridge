import Foundation

enum AdbChecks {
    static let all: [(String, () throws -> Void)] = [
        ("parsesAdbDeviceList", parsesAdbDeviceList),
        ("selectsRequestedTransport", selectsRequestedTransport),
        ("honorsChosenPhoneOnEitherTransport", honorsChosenPhoneOnEitherTransport),
        ("prefersAutomaticWirelessDiscovery", prefersAutomaticWirelessDiscovery),
        ("rejectsAmbiguousPhones", rejectsAmbiguousPhones),
        ("findsLoopbackPort", findsLoopbackPort),
    ]

    static func parsesAdbDeviceList() throws {
        let devices = AdbDeviceDiscovery.parse("""
        * daemon started successfully
        List of devices attached
        R5GL74T017N            device usb:1-1 product:q5q model:SM_F971U1 device:q5q transport_id:3
        192.168.50.182:45079   device product:CPH2797 model:CPH2797 device:OP5E8BL1 transport_id:72
        emulator-5554          unauthorized transport_id:9
        """)
        try equal(3, devices.count)
        try equal("SM_F971U1", devices[0].label)
        try check(!devices[0].isWireless)
        try check(devices[1].isWireless)
        try check(!devices[2].isAuthorized)
        try equal("emulator-5554", devices[2].label)
    }

    static func selectsRequestedTransport() throws {
        let usb = AdbDevice(serial: "R5GL74T017N", state: "device", description: "model:SM_F971U1")
        let wireless = AdbDevice(serial: "adb-R5GL74T017N-example._adb-tls-connect._tcp", state: "device", description: "model:SM_F971U1")
        try equal(usb, try AdbDeviceDiscovery.select([usb, wireless], requestedSerial: nil, mode: .usb))
        try equal(wireless, try AdbDeviceDiscovery.select([usb, wireless], requestedSerial: nil, mode: .wireless))
        try check(AdbDevice.isWirelessSerial("192.168.1.20:37123"))
    }

    static func honorsChosenPhoneOnEitherTransport() throws {
        let pixel = AdbDevice(serial: "100.64.0.10:5555", state: "device", description: "model:Pixel_11_Pro")
        let oppo = AdbDevice(serial: "192.168.50.182:45079", state: "device", description: "model:CPH2797")
        try equal(oppo, try AdbDeviceDiscovery.select([pixel, oppo], requestedSerial: oppo.serial, mode: .usb))
        do {
            _ = try AdbDeviceDiscovery.select([pixel], requestedSerial: oppo.serial, mode: .wireless)
            throw CheckFailure(description: "missing chosen phone was accepted")
        } catch let error as FoldBridgeError {
            try check(error.message.contains("was not found"))
        }
    }

    static func prefersAutomaticWirelessDiscovery() throws {
        let stale = AdbDevice(serial: "10.88.66.224:33863", state: "offline", description: "model:SM_F971U1")
        let current = AdbDevice(serial: "adb-R5GL74T017N-current._adb-tls-connect._tcp", state: "device", description: "model:SM_F971U1")
        try equal(current, AdbDeviceDiscovery.trySelectSingleAuthorizedWireless([stale, current]))
        try equal(nil, AdbDeviceDiscovery.trySelectSingleAuthorizedWireless([
            current, AdbDevice(serial: "192.168.1.30:42001", state: "device", description: "model:Pixel_9_Pro"),
        ]))
    }

    static func rejectsAmbiguousPhones() throws {
        let first = AdbDevice(serial: "192.168.1.30:42001", state: "device", description: "")
        let second = AdbDevice(serial: "192.168.1.31:42001", state: "device", description: "")
        do {
            _ = try AdbDeviceDiscovery.select([first, second], requestedSerial: nil, mode: .wireless)
            throw CheckFailure(description: "ambiguous phones were accepted")
        } catch let error as FoldBridgeError {
            try check(error.message.hasPrefix("Multiple authorized"))
            try check(!ReconnectPolicy.isRetryable(error))
        }
    }

    static func findsLoopbackPort() throws {
        let port = try LoopbackPort.findAvailable()
        try check(port > 0 && port < 65_536)
    }
}
