//! 这个网址能不能去：协议、是不是同一台机器、是不是只在内网有意义。

use std::net::{Ipv4Addr, Ipv6Addr};

use markio_base::{Error, Result};
use url::{Host, Url};

/// 检查用户填的地址：只收 http 和 https，不收夹在地址里的密码。
///
/// 明文传输会把密码和文档都露在路上，只有连本机时默认允许。
pub(crate) fn parse_address(text: &str, allow_insecure: bool) -> Result<Url> {
    let url = Url::parse(text.trim()).map_err(|_| Error::invalid("地址写得不对，要以 https:// 开头"))?;
    if !matches!(url.scheme(), "http" | "https") || url.host().is_none() {
        return Err(Error::invalid("地址要以 https:// 或 http:// 开头"));
    }
    if !url.username().is_empty() || url.password().is_some() {
        return Err(Error::invalid("不要把账号和密码写在地址里，请填到专门的地方"));
    }
    if url.query().is_some() || url.fragment().is_some() {
        return Err(Error::invalid("地址里不能有 ? 和 # 后面的部分"));
    }
    if url.scheme() == "http" && !allow_insecure && !is_loopback(&url) {
        return Err(Error::invalid("http:// 会明文传输密码和文档，请改用 https://，或者明确允许明文"));
    }
    Ok(url)
}

pub(crate) fn same_origin(a: &Url, b: &Url) -> bool {
    a.scheme() == b.scheme() && a.host() == b.host() && a.port_or_known_default() == b.port_or_known_default()
}

pub(crate) fn is_loopback(url: &Url) -> bool {
    match url.host() {
        Some(Host::Domain(name)) => name.eq_ignore_ascii_case("localhost"),
        Some(Host::Ipv4(ip)) => ip.is_loopback(),
        Some(Host::Ipv6(ip)) => ip.is_loopback(),
        None => false,
    }
}

/// 只在内网有意义的地址。服务器让我们从外面跳到这里，多半是想借我们探测内网。
pub(crate) fn is_private(url: &Url) -> bool {
    match url.host() {
        Some(Host::Domain(name)) => {
            let name = name.to_ascii_lowercase();
            name == "localhost" || [".localhost", ".local", ".lan", ".internal"].iter().any(|end| name.ends_with(end))
        }
        Some(Host::Ipv4(ip)) => is_private_v4(ip),
        Some(Host::Ipv6(ip)) => is_private_v6(ip),
        None => true,
    }
}

fn is_private_v4(ip: Ipv4Addr) -> bool {
    // 100.64/10 是运营商内网，不少组网工具也用它。
    let carrier = ip.octets()[0] == 100 && ip.octets()[1] & 0xc0 == 64;
    ip.is_private() || ip.is_loopback() || ip.is_link_local() || ip.is_unspecified() || ip.is_broadcast() || carrier
}

fn is_private_v6(ip: Ipv6Addr) -> bool {
    if let Some(inner) = ip.to_ipv4_mapped() {
        return is_private_v4(inner);
    }
    ip.is_loopback() || ip.is_unspecified() || ip.is_unique_local() || ip.is_unicast_link_local()
}

#[cfg(test)]
mod tests {
    use super::*;
    use markio_base::Code;

    #[test]
    fn 地址里的坑都挡在外面() {
        let bad = [
            "",
            "nas.example.com/dav",
            "ftp://nas.example.com/",
            "https://u:p@nas.example.com/",
            "https://u@nas.example.com/",
            "https://nas.example.com/?a=1",
            "https://nas.example.com/#x",
            "http://nas.example.com/dav",
            "http://192.168.1.2/dav",
        ];
        for text in bad {
            let error = parse_address(text, false).unwrap_err();
            assert_eq!(error.code(), Code::Invalid, "{text}");
            assert!(!error.message().contains("u:p"));
        }
        for text in
            ["https://nas.example.com/dav", " http://127.0.0.1:8080/ ", "http://localhost/", "http://[::1]:5005/"]
        {
            assert!(parse_address(text, false).is_ok(), "{text}");
        }
        assert!(parse_address("http://192.168.1.2/dav", true).is_ok());
    }

    #[test]
    fn 认得出内网地址() {
        let inside = [
            "http://localhost/",
            "http://a.localhost/",
            "http://nas.local/",
            "http://10.1.2.3/",
            "http://172.16.0.1/",
            "http://192.168.0.1/",
            "http://169.254.169.254/",
            "http://100.64.0.1/",
            "http://127.0.0.2/",
            "http://0.0.0.0/",
            "http://[::1]/",
            "http://[fd00::1]/",
            "http://[fe80::1]/",
            "http://[::ffff:10.0.0.1]/",
            "http://[::ffff:127.0.0.1]/",
        ];
        for text in inside {
            assert!(is_private(&Url::parse(text).unwrap()), "{text}");
        }
        for text in [
            "https://example.com/",
            "http://8.8.8.8/",
            "http://100.128.0.1/",
            "http://172.32.0.1/",
            "http://[2606:4700::1]/",
        ] {
            assert!(!is_private(&Url::parse(text).unwrap()), "{text}");
        }
    }

    #[test]
    fn 同源要协议主机端口都一样() {
        let same = |a: &str, b: &str| same_origin(&Url::parse(a).unwrap(), &Url::parse(b).unwrap());
        assert!(same("https://a.example/x", "https://A.example:443/y"));
        assert!(!same("https://a.example/", "http://a.example/"));
        assert!(!same("https://a.example/", "https://b.example/"));
        assert!(!same("https://a.example/", "https://a.example:8443/"));
    }
}
