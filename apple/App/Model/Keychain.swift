import Foundation
import MarkioLibrary
import Security

/// 密码和令牌放在系统钥匙串里，只留在这台设备上。
struct Keychain: SecretStore {
    private let service = "com.welape.markio"

    func secret(for name: String) throws -> String? {
        var query = item(name)
        query[kSecReturnData] = true
        var found: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &found)
        if status == errSecItemNotFound { return nil }
        // 开机后还没解锁过，过一会儿就读得到，不用叫人来管。
        if status == errSecInteractionNotAllowed { throw Trouble(.offline, "解锁一次以后才能同步") }
        // 别的都要人重新填一次，不能不声不响。
        if status != errSecSuccess { throw Trouble(.badCredentials, "存着的密码打不开了，请重新填一次：\(Self.reason(status))") }
        return (found as? Data).map { String(decoding: $0, as: UTF8.self) }
    }

    func set(_ secret: String?, for name: String) throws {
        guard let secret else { return try remove(name) }
        let data = Data(secret.utf8)
        let status = SecItemUpdate(item(name) as CFDictionary, [kSecValueData: data] as CFDictionary)
        guard status == errSecItemNotFound else { return try check(status) }
        var new = item(name)
        new[kSecValueData] = data
        // 锁屏时后台也要能同步，所以是第一次解锁以后都读得到。
        new[kSecAttrAccessible] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        try check(SecItemAdd(new as CFDictionary, nil))
    }

    private func remove(_ name: String) throws {
        let status = SecItemDelete(item(name) as CFDictionary)
        if status != errSecItemNotFound { try check(status) }
    }

    private func item(_ name: String) -> [CFString: Any] {
        [kSecClass: kSecClassGenericPassword, kSecAttrService: service, kSecAttrAccount: name, kSecUseDataProtectionKeychain: true]
    }

    private func check(_ status: OSStatus) throws {
        guard status != errSecSuccess else { return }
        throw Trouble(.other, "钥匙串打不开：\(Self.reason(status))")
    }

    private static func reason(_ status: OSStatus) -> String { SecCopyErrorMessageString(status, nil) as String? ?? "\(status)" }
}
