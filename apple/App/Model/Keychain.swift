import Foundation
import MarkioCore
import Security

/// 密码和令牌放在系统钥匙串里，只留在这台设备上。
final class Keychain: Vault {
    private let service = "com.welape.markio"

    func get(name: String) throws -> String? {
        var query = item(name)
        query[kSecReturnData] = true
        var found: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &found)
        if status == errSecItemNotFound { return nil }
        try check(status)
        return (found as? Data).map { String(decoding: $0, as: UTF8.self) }
    }

    func set(name: String, value: String) throws {
        let data = Data(value.utf8)
        let status = SecItemUpdate(item(name) as CFDictionary, [kSecValueData: data] as CFDictionary)
        guard status == errSecItemNotFound else { return try check(status) }
        var new = item(name)
        new[kSecValueData] = data
        // 锁屏时后台也要能同步，所以是第一次解锁以后都读得到。
        new[kSecAttrAccessible] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        try check(SecItemAdd(new as CFDictionary, nil))
    }

    func remove(name: String) throws {
        let status = SecItemDelete(item(name) as CFDictionary)
        if status != errSecItemNotFound { try check(status) }
    }

    private func item(_ name: String) -> [CFString: Any] {
        [kSecClass: kSecClassGenericPassword, kSecAttrService: service, kSecAttrAccount: name, kSecUseDataProtectionKeychain: true]
    }

    private func check(_ status: OSStatus) throws {
        guard status != errSecSuccess else { return }
        let reason = SecCopyErrorMessageString(status, nil) as String? ?? "\(status)"
        throw Trouble.Failed(code: "internal", message: "钥匙串打不开：\(reason)")
    }
}
