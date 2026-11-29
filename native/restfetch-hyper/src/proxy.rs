use std::sync::Arc;
use std::time::Duration;

use bytes::Bytes;
use http::header::{HOST, PROXY_AUTHORIZATION};
use http::{HeaderValue, Request, Response, Uri};
use http_body_util::Full;
use hyper::body::Incoming;
use hyper_util::rt::{TokioExecutor, TokioIo};
use rustls::ClientConfig;
use rustls::pki_types::ServerName;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpStream;
use tokio_rustls::TlsConnector;

use crate::abi::{RF_ERR_CONNECT, RF_ERR_HTTP, RF_ERR_TLS, RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE};

pub fn resolve_proxy_for_uri(target: &Uri, explicit_proxy: Option<&Uri>) -> Option<Uri> {
    if let Some(proxy) = explicit_proxy {
        return Some(proxy.clone());
    }

    let host = target.host()?;
    if is_no_proxy_match(host) {
        return None;
    }

    let is_https = target
        .scheme_str()
        .map(|s| s.eq_ignore_ascii_case("https"))
        .unwrap_or(false);

    let env_val = if is_https {
        std::env::var("HTTPS_PROXY")
            .or_else(|_| std::env::var("https_proxy"))
            .ok()
    } else {
        std::env::var("HTTP_PROXY")
            .or_else(|_| std::env::var("http_proxy"))
            .ok()
    };

    let raw = env_val?.trim().to_owned();
    if raw.is_empty() {
        return None;
    }
    raw.parse::<Uri>().ok()
}

fn is_no_proxy_match(host: &str) -> bool {
    let Ok(no_proxy) = std::env::var("NO_PROXY").or_else(|_| std::env::var("no_proxy")) else {
        return false;
    };
    let host_lower = host.trim_matches(|c| c == '[' || c == ']').to_ascii_lowercase();
    for entry in no_proxy.split(',') {
        let e = entry.trim().to_ascii_lowercase();
        if e.is_empty() {
            continue;
        }
        if e == "*" {
            return true;
        }
        let rule_host = e.split(':').next().unwrap_or("");
        if let Some(suffix) = rule_host.strip_prefix('.') {
            if host_lower == suffix || host_lower.ends_with(&format!(".{suffix}")) {
                return true;
            }
        } else if host_lower == rule_host || host_lower.ends_with(&format!(".{rule_host}")) {
            return true;
        }
    }
    false
}

pub async fn send_via_proxy(
    proxy_uri: &Uri,
    tls_config: Arc<ClientConfig>,
    mut req: Request<Full<Bytes>>,
    connect_timeout: Option<Duration>,
    http_version_mode: u8,
) -> Result<Response<Incoming>, (i32, String)> {
    let proxy_host = proxy_uri
        .host()
        .ok_or_else(|| (RF_ERR_CONNECT, "proxy URI missing host".to_owned()))?;
    let proxy_port = proxy_uri.port_u16().unwrap_or(8080);
    let proxy_addr = format!("{proxy_host}:{proxy_port}");

    let mut tcp = if let Some(dur) = connect_timeout {
        tokio::time::timeout(dur, TcpStream::connect(&proxy_addr))
            .await
            .map_err(|_| (RF_ERR_CONNECT, format!("proxy connect timed out: {proxy_addr}")))?
            .map_err(|e| (RF_ERR_CONNECT, format!("proxy connect failed: {e}")))?
    } else {
        TcpStream::connect(&proxy_addr)
            .await
            .map_err(|e| (RF_ERR_CONNECT, format!("proxy connect failed: {e}")))?
    };
    let _ = tcp.set_nodelay(true);

    let proxy_auth = extract_proxy_auth_header(proxy_uri);
    let is_https = req
        .uri()
        .scheme_str()
        .map(|s| s.eq_ignore_ascii_case("https"))
        .unwrap_or(false);

    if !is_https {
        if let Some(auth_val) = proxy_auth {
            if !req.headers().contains_key(PROXY_AUTHORIZATION) {
                req.headers_mut().insert(PROXY_AUTHORIZATION, auth_val);
            }
        }
        if !req.headers().contains_key(HOST) {
            if let Some(authority) = req.uri().authority() {
                if let Ok(hv) = HeaderValue::from_str(authority.as_str()) {
                    req.headers_mut().insert(HOST, hv);
                }
            }
        }

        let io = TokioIo::new(tcp);
        let (mut sender, conn) = hyper::client::conn::http1::handshake(io)
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("proxy HTTP/1 handshake failed: {e}")))?;
        tokio::spawn(async move {
            let _ = conn.await;
        });

        return sender
            .send_request(req)
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("proxy HTTP request failed: {e}")));
    }

    // HTTPS over HTTP CONNECT tunnel
    let target_host = req
        .uri()
        .host()
        .ok_or_else(|| (RF_ERR_CONNECT, "target URI missing host".to_owned()))?
        .to_owned();
    let target_port = req.uri().port_u16().unwrap_or(443);
    let target_authority = format!("{target_host}:{target_port}");

    let mut connect_req = format!(
        "CONNECT {target_authority} HTTP/1.1\r\nHost: {target_authority}\r\n"
    );
    if let Some(auth_val) = proxy_auth {
        if let Ok(s) = auth_val.to_str() {
            connect_req.push_str(&format!("Proxy-Authorization: {s}\r\n"));
        }
    }
    connect_req.push_str("\r\n");

    tcp.write_all(connect_req.as_bytes())
        .await
        .map_err(|e| (RF_ERR_CONNECT, format!("proxy CONNECT write failed: {e}")))?;

    let mut resp_buf = Vec::with_capacity(512);
    let mut byte = [0u8; 1];
    while resp_buf.len() < 8192 {
        let n = tcp
            .read(&mut byte)
            .await
            .map_err(|e| (RF_ERR_CONNECT, format!("proxy CONNECT read failed: {e}")))?;
        if n == 0 {
            return Err((RF_ERR_CONNECT, "proxy closed connection during CONNECT".to_owned()));
        }
        resp_buf.push(byte[0]);
        if resp_buf.ends_with(b"\r\n\r\n") {
            break;
        }
    }

    let status_line = std::str::from_utf8(&resp_buf)
        .unwrap_or("")
        .lines()
        .next()
        .unwrap_or("");
    if !status_line.contains(" 200") {
        return Err((
            RF_ERR_CONNECT,
            format!("proxy CONNECT rejected: {status_line}"),
        ));
    }

    let server_name = ServerName::try_from(target_host.clone())
        .map_err(|e| (RF_ERR_TLS, format!("invalid TLS server name '{target_host}': {e}")))?;
    let tls_stream = TlsConnector::from(tls_config)
        .connect(server_name, tcp)
        .await
        .map_err(|e| (RF_ERR_TLS, format!("TLS handshake over proxy failed: {e}")))?;

    let negotiated_h2 = tls_stream
        .get_ref()
        .1
        .alpn_protocol()
        .map(|p| p == b"h2")
        .unwrap_or(false);

    // Ensure origin-form URI for HTTP/1.1 inside tunnel
    if !negotiated_h2 && http_version_mode != RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE {
        if !req.headers().contains_key(HOST) {
            if let Some(authority) = req.uri().authority() {
                if let Ok(hv) = HeaderValue::from_str(authority.as_str()) {
                    req.headers_mut().insert(HOST, hv);
                }
            }
        }
        let path_and_query = req
            .uri()
            .path_and_query()
            .map(|pq| pq.as_str())
            .unwrap_or("/");
        if let Ok(origin_uri) = path_and_query.parse::<Uri>() {
            *req.uri_mut() = origin_uri;
        }

        let io = TokioIo::new(tls_stream);
        let (mut sender, conn) = hyper::client::conn::http1::handshake(io)
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("HTTPS HTTP/1 handshake failed: {e}")))?;
        tokio::spawn(async move {
            let _ = conn.await;
        });
        sender
            .send_request(req)
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("HTTPS HTTP/1 request failed: {e}")))
    } else {
        let io = TokioIo::new(tls_stream);
        let (mut sender, conn) = hyper::client::conn::http2::handshake(TokioExecutor::new(), io)
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("HTTPS HTTP/2 handshake failed: {e}")))?;
        tokio::spawn(async move {
            let _ = conn.await;
        });
        sender
            .send_request(req)
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("HTTPS HTTP/2 request failed: {e}")))
    }
}

fn extract_proxy_auth_header(proxy_uri: &Uri) -> Option<HeaderValue> {
    let authority = proxy_uri.authority()?.as_str();
    let (userinfo, _) = authority.split_once('@')?;
    let encoded = base64_encode(userinfo.as_bytes());
    HeaderValue::from_str(&format!("Basic {encoded}")).ok()
}

fn base64_encode(input: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(input.len().div_ceil(3) * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let triple = (b0 << 16) | (b1 << 8) | b2;
        out.push(TABLE[((triple >> 18) & 0x3F) as usize] as char);
        out.push(TABLE[((triple >> 12) & 0x3F) as usize] as char);
        if chunk.len() > 1 {
            out.push(TABLE[((triple >> 6) & 0x3F) as usize] as char);
        } else {
            out.push('=');
        }
        if chunk.len() > 2 {
            out.push(TABLE[(triple & 0x3F) as usize] as char);
        } else {
            out.push('=');
        }
    }
    out
}
