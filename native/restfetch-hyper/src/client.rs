use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use bytes::Bytes;
use http::header::{AUTHORIZATION, CONTENT_ENCODING, CONTENT_LENGTH, COOKIE, HeaderName, HeaderValue, LOCATION, PROXY_AUTHORIZATION, USER_AGENT, ACCEPT_ENCODING};
use http::{HeaderMap, Method, Request, StatusCode, Uri, Version};
use http_body_util::{BodyExt, Full};
use hyper::body::Incoming;
use hyper_rustls::{HttpsConnector, HttpsConnectorBuilder};
use hyper_util::client::legacy::connect::HttpConnector;
use hyper_util::client::legacy::Client;
use hyper_util::rt::TokioExecutor;
use tokio::runtime::Runtime;
use tokio::sync::oneshot;

use crate::abi::*;
use crate::decompress::maybe_decompress;
use crate::proxy::{resolve_proxy_for_uri, send_via_proxy};
use crate::tls::build_tls_config;

type HyperInnerClient = Client<HttpsConnector<HttpConnector>, Full<Bytes>>;

#[derive(Clone)]
pub struct ClientSettings {
    pub http_version_mode: u8,
    pub auto_decompress: bool,
    pub follow_redirects: bool,
    pub max_redirects: u8,
    pub connect_timeout: Option<Duration>,
    pub proxy_uri: Option<Uri>,
    pub tls_config: Arc<rustls::ClientConfig>,
    pub user_agent: Option<HeaderValue>,
}

pub struct InflightRegistry {
    next_id: AtomicU64,
    ops: Mutex<HashMap<u64, oneshot::Sender<()>>>,
}

impl InflightRegistry {
    pub fn new() -> Self {
        Self {
            next_id: AtomicU64::new(1),
            ops: Mutex::new(HashMap::new()),
        }
    }

    pub fn register(&self) -> (u64, oneshot::Receiver<()>) {
        let id = self.next_id.fetch_add(1, Ordering::Relaxed);
        let (tx, rx) = oneshot::channel();
        if let Ok(mut guard) = self.ops.lock() {
            guard.insert(id, tx);
        }
        (id, rx)
    }

    pub fn complete(&self, id: u64) {
        if let Ok(mut guard) = self.ops.lock() {
            guard.remove(&id);
        }
    }

    pub fn cancel(&self, id: u64) -> bool {
        let tx = self.ops.lock().ok().and_then(|mut guard| guard.remove(&id));
        if let Some(tx) = tx {
            let _ = tx.send(());
            true
        } else {
            false
        }
    }

    pub fn cancel_all(&self) {
        if let Ok(mut guard) = self.ops.lock() {
            for (_, tx) in guard.drain() {
                let _ = tx.send(());
            }
        }
    }
}

pub struct RfHyperClient {
    pub rt: Runtime,
    pub client: HyperInnerClient,
    pub settings: ClientSettings,
    pub inflight: Arc<InflightRegistry>,
}

pub struct StreamBodyState {
    pub incoming: Incoming,
    pub pending: Bytes,
    pub eof: bool,
}

pub struct RfHyperResponse {
    pub status_code: u16,
    pub http_version: u8,
    pub is_streaming: bool,
    pub body_bytes: Bytes,
    pub _headers_storage: Box<[u8]>,
    pub headers: Box<[RfHyperHeader]>,
    pub stream: Option<Arc<tokio::sync::Mutex<StreamBodyState>>>,
}

impl RfHyperResponse {
    fn from_parts(
        status: StatusCode,
        version: Version,
        header_map: &HeaderMap,
        body_bytes: Bytes,
        stream: Option<Incoming>,
    ) -> Self {
        let mut total_bytes = 0usize;
        for (k, v) in header_map.iter() {
            total_bytes += k.as_str().len() + v.as_bytes().len();
        }

        let mut storage_vec = Vec::with_capacity(total_bytes);
        let mut offsets: Vec<(usize, usize, usize, usize)> = Vec::with_capacity(header_map.len());
        for (k, v) in header_map.iter() {
            let k_bytes = k.as_str().as_bytes();
            let v_bytes = v.as_bytes();
            let k_off = storage_vec.len();
            storage_vec.extend_from_slice(k_bytes);
            let v_off = storage_vec.len();
            storage_vec.extend_from_slice(v_bytes);
            offsets.push((k_off, k_bytes.len(), v_off, v_bytes.len()));
        }

        // Convert to immutable Box<[u8]> BEFORE constructing pointers so the buffer address never moves.
        let storage = storage_vec.into_boxed_slice();
        let base_ptr = storage.as_ptr();
        let mut headers_vec = Vec::with_capacity(offsets.len());
        for (k_off, k_len, v_off, v_len) in offsets {
            headers_vec.push(RfHyperHeader {
                name_ptr: unsafe { base_ptr.add(k_off) },
                name_len: k_len,
                value_ptr: unsafe { base_ptr.add(v_off) },
                value_len: v_len,
            });
        }

        let http_version = match version {
            Version::HTTP_10 => 10,
            Version::HTTP_11 => 11,
            Version::HTTP_2 => 20,
            Version::HTTP_3 => 30,
            _ => 11,
        };

        let is_streaming = stream.is_some();
        let stream_arc = stream.map(|incoming| {
            Arc::new(tokio::sync::Mutex::new(StreamBodyState {
                incoming,
                pending: Bytes::new(),
                eof: false,
            }))
        });

        Self {
            status_code: status.as_u16(),
            http_version,
            is_streaming,
            body_bytes,
            _headers_storage: storage,
            headers: headers_vec.into_boxed_slice(),
            stream: stream_arc,
        }
    }

    pub fn view(&self) -> RfHyperResponseView {
        RfHyperResponseView {
            status_code: self.status_code,
            http_version: self.http_version,
            is_streaming: if self.is_streaming { 1 } else { 0 },
            _reserved: 0,
            body_ptr: if self.body_bytes.is_empty() {
                std::ptr::null()
            } else {
                self.body_bytes.as_ptr()
            },
            body_len: self.body_bytes.len(),
            headers_ptr: if self.headers.is_empty() {
                std::ptr::null()
            } else {
                self.headers.as_ptr()
            },
            headers_count: self.headers.len(),
        }
    }
}

pub fn create_client(cfg: &RfHyperClientConfig) -> Result<RfHyperClient, String> {
    let worker_threads = if cfg.worker_threads > 0 {
        cfg.worker_threads as usize
    } else {
        std::thread::available_parallelism()
            .map(|n| n.get().clamp(2, 4))
            .unwrap_or(2)
    };

    let rt = tokio::runtime::Builder::new_multi_thread()
        .worker_threads(worker_threads)
        .enable_all()
        .thread_name("rf-hyper-worker")
        .build()
        .map_err(|e| format!("failed to create Tokio runtime: {e}"))?;

    let mut http_connector = HttpConnector::new();
    http_connector.enforce_http(false);
    http_connector.set_nodelay(true);
    if cfg.connect_timeout_ms > 0 {
        http_connector.set_connect_timeout(Some(Duration::from_millis(cfg.connect_timeout_ms)));
    }

    let tls_config = build_tls_config(cfg.danger_accept_invalid_certs != 0)?;
    let mut proxy_tls = tls_config.clone();
    proxy_tls.alpn_protocols = match cfg.http_version_mode {
        RF_HTTP_VERSION_1_ONLY => vec![b"http/1.1".to_vec()],
        RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE => vec![b"h2".to_vec()],
        _ => vec![b"h2".to_vec(), b"http/1.1".to_vec()],
    };
    let shared_tls = Arc::new(proxy_tls);
    let https_builder = HttpsConnectorBuilder::new()
        .with_tls_config(tls_config)
        .https_or_http();

    let connector = match cfg.http_version_mode {
        RF_HTTP_VERSION_1_ONLY => https_builder.enable_http1().wrap_connector(http_connector),
        RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE => https_builder.enable_http2().wrap_connector(http_connector),
        RF_HTTP_VERSION_AUTO | _ => https_builder.enable_http1().enable_http2().wrap_connector(http_connector),
    };

    let pool_max_idle = if cfg.pool_max_idle_per_host > 0 {
        cfg.pool_max_idle_per_host as usize
    } else {
        64
    };
    let pool_idle_ms = if cfg.pool_idle_timeout_ms > 0 {
        cfg.pool_idle_timeout_ms
    } else {
        90_000
    };

    let mut builder = Client::builder(TokioExecutor::new());
    builder
        .pool_max_idle_per_host(pool_max_idle)
        .pool_idle_timeout(Duration::from_millis(pool_idle_ms));

    if cfg.http_version_mode == RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE {
        builder.http2_only(true);
    }

    let client = builder.build(connector);

    let user_agent = if !cfg.user_agent_ptr.is_null() && cfg.user_agent_len > 0 {
        let slice = unsafe { std::slice::from_raw_parts(cfg.user_agent_ptr, cfg.user_agent_len) };
        let val = HeaderValue::from_bytes(slice)
            .map_err(|e| format!("invalid default User-Agent header: {e}"))?;
        Some(val)
    } else {
        None
    };

    let proxy_uri = if !cfg.proxy_url_ptr.is_null() && cfg.proxy_url_len > 0 {
        let slice = unsafe { std::slice::from_raw_parts(cfg.proxy_url_ptr, cfg.proxy_url_len) };
        let s = std::str::from_utf8(slice).map_err(|e| format!("invalid UTF-8 proxy URL: {e}"))?;
        let uri = s
            .parse::<Uri>()
            .map_err(|e| format!("invalid proxy URL '{s}': {e}"))?;
        Some(uri)
    } else {
        None
    };

    let connect_timeout = if cfg.connect_timeout_ms > 0 {
        Some(Duration::from_millis(cfg.connect_timeout_ms))
    } else {
        None
    };

    Ok(RfHyperClient {
        rt,
        client,
        settings: ClientSettings {
            http_version_mode: cfg.http_version_mode,
            auto_decompress: cfg.auto_decompress != 0,
            follow_redirects: cfg.follow_redirects != 0,
            max_redirects: if cfg.max_redirects > 0 { cfg.max_redirects } else { 10 },
            connect_timeout,
            proxy_uri,
            tls_config: shared_tls,
            user_agent,
        },
        inflight: Arc::new(InflightRegistry::new()),
    })
}

pub struct OwnedRequestInput {
    pub method: Method,
    pub uri: Uri,
    pub headers: Vec<(HeaderName, HeaderValue)>,
    pub body: Bytes,
    pub stream_mode: bool,
    pub timeout_ms: u64,
}

pub async fn execute_send(
    client: HyperInnerClient,
    settings: ClientSettings,
    input: OwnedRequestInput,
) -> Result<Box<RfHyperResponse>, (i32, String)> {
    let timeout_ms = input.timeout_ms;
    let fut = execute_send_inner(client, settings, input);
    if timeout_ms > 0 {
        match tokio::time::timeout(Duration::from_millis(timeout_ms), fut).await {
            Ok(res) => res,
            Err(_) => Err((RF_ERR_TIMEOUT, "request timed out".to_owned())),
        }
    } else {
        fut.await
    }
}

async fn execute_send_inner(
    client: HyperInnerClient,
    settings: ClientSettings,
    input: OwnedRequestInput,
) -> Result<Box<RfHyperResponse>, (i32, String)> {
    let mut current_method = input.method;
    let mut current_uri = input.uri;
    let mut current_headers = input.headers;
    let mut current_body = input.body;
    let mut redirects_done: u8 = 0;

    loop {
        let mut req_builder = Request::builder()
            .method(current_method.clone())
            .uri(current_uri.clone());

        if settings.http_version_mode == RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE {
            req_builder = req_builder.version(Version::HTTP_2);
        }

        let mut has_accept_encoding = false;
        let mut has_user_agent = false;

        if let Some(hmap) = req_builder.headers_mut() {
            for (k, v) in &current_headers {
                if *k == ACCEPT_ENCODING {
                    has_accept_encoding = true;
                } else if *k == USER_AGENT {
                    has_user_agent = true;
                }
                hmap.append(k.clone(), v.clone());
            }

            if settings.auto_decompress && !input.stream_mode && !has_accept_encoding {
                hmap.insert(ACCEPT_ENCODING, HeaderValue::from_static("gzip, deflate, br"));
            }

            if !has_user_agent {
                if let Some(ref ua) = settings.user_agent {
                    hmap.insert(USER_AGENT, ua.clone());
                }
            }
        }

        let req = req_builder
            .body(Full::new(current_body.clone()))
            .map_err(|e| (RF_ERR_INVALID_ARG, format!("failed to build request: {e}")))?;

        let resp = if let Some(proxy) = resolve_proxy_for_uri(&current_uri, settings.proxy_uri.as_ref()) {
            send_via_proxy(
                &proxy,
                settings.tls_config.clone(),
                req,
                settings.connect_timeout,
                settings.http_version_mode,
            )
            .await?
        } else {
            client.request(req).await.map_err(classify_client_error)?
        };
        let status = resp.status();

        if settings.follow_redirects && is_redirect_status(status) {
            if let Some(loc_val) = resp.headers().get(LOCATION) {
                if redirects_done >= settings.max_redirects {
                    return Err((
                        RF_ERR_REDIRECT,
                        format!("maximum redirect limit ({}) exceeded", settings.max_redirects),
                    ));
                }

                let loc_str = loc_val
                    .to_str()
                    .map_err(|e| (RF_ERR_REDIRECT, format!("invalid Location header: {e}")))?;
                let next_uri = resolve_redirect_uri(&current_uri, loc_str)
                    .map_err(|e| (RF_ERR_REDIRECT, e))?;

                if !same_origin(&current_uri, &next_uri) {
                    current_headers.retain(|(k, _)| {
                        *k != AUTHORIZATION && *k != COOKIE && *k != PROXY_AUTHORIZATION
                    });
                }

                if matches!(
                    status,
                    StatusCode::MOVED_PERMANENTLY | StatusCode::FOUND | StatusCode::SEE_OTHER
                ) && current_method != Method::GET
                    && current_method != Method::HEAD
                {
                    current_method = Method::GET;
                    current_body = Bytes::new();
                    current_headers.retain(|(k, _)| *k != CONTENT_LENGTH);
                }

                current_uri = next_uri;
                redirects_done += 1;
                continue;
            }
        }

        let version = resp.version();
        let mut headers = resp.headers().clone();

        if input.stream_mode {
            let incoming = resp.into_body();
            let rf_resp = RfHyperResponse::from_parts(
                status,
                version,
                &headers,
                Bytes::new(),
                Some(incoming),
            );
            return Ok(Box::new(rf_resp));
        }

        let collected = resp
            .into_body()
            .collect()
            .await
            .map_err(|e| (RF_ERR_HTTP, format!("failed reading response body: {e}")))?;
        let mut body_bytes = collected.to_bytes();

        if settings.auto_decompress {
            let enc = headers
                .get(CONTENT_ENCODING)
                .and_then(|v| v.to_str().ok())
                .map(str::to_owned);
            if let Some(decoded) =
                maybe_decompress(enc.as_deref(), &body_bytes).map_err(|e| (RF_ERR_DECOMPRESS, e))?
            {
                body_bytes = decoded;
                headers.remove(CONTENT_ENCODING);
                headers.remove(CONTENT_LENGTH);
            }
        }

        let rf_resp = RfHyperResponse::from_parts(status, version, &headers, body_bytes, None);
        return Ok(Box::new(rf_resp));
    }
}

pub async fn execute_body_read(
    stream: Arc<tokio::sync::Mutex<StreamBodyState>>,
    dst_ptr: usize,
    dst_len: usize,
) -> Result<usize, (i32, String)> {
    if dst_len == 0 {
        return Ok(0);
    }

    let mut state = stream.lock().await;
    let dst = unsafe { std::slice::from_raw_parts_mut(dst_ptr as *mut u8, dst_len) };

    if !state.pending.is_empty() {
        let n = state.pending.len().min(dst_len);
        dst[..n].copy_from_slice(&state.pending[..n]);
        let _ = state.pending.split_to(n);
        return Ok(n);
    }

    if state.eof {
        return Ok(0);
    }

    loop {
        match state.incoming.frame().await {
            Some(Ok(frame)) => {
                if let Ok(mut data) = frame.into_data() {
                    if data.is_empty() {
                        continue;
                    }
                    let n = data.len().min(dst_len);
                    dst[..n].copy_from_slice(&data[..n]);
                    if data.len() > n {
                        let _ = data.split_to(n);
                        state.pending = data;
                    }
                    return Ok(n);
                }
            }
            Some(Err(e)) => {
                state.eof = true;
                return Err((RF_ERR_HTTP, format!("stream body read failed: {e}")));
            }
            None => {
                state.eof = true;
                return Ok(0);
            }
        }
    }
}

fn classify_client_error(e: hyper_util::client::legacy::Error) -> (i32, String) {
    let msg = e.to_string();
    let code = if e.is_connect() {
        if msg.contains("tls") || msg.contains("TLS") || msg.contains("certificate") {
            RF_ERR_TLS
        } else {
            RF_ERR_CONNECT
        }
    } else {
        RF_ERR_HTTP
    };
    (code, msg)
}

fn is_redirect_status(status: StatusCode) -> bool {
    matches!(
        status,
        StatusCode::MOVED_PERMANENTLY
            | StatusCode::FOUND
            | StatusCode::SEE_OTHER
            | StatusCode::TEMPORARY_REDIRECT
            | StatusCode::PERMANENT_REDIRECT
    )
}

fn same_origin(a: &Uri, b: &Uri) -> bool {
    a.scheme_str().eq_ignore_ascii_case_opt(b.scheme_str())
        && a.host().eq_ignore_ascii_case_opt(b.host())
        && effective_port(a) == effective_port(b)
}

trait OptAsciiEq {
    fn eq_ignore_ascii_case_opt(self, other: Self) -> bool;
}

impl OptAsciiEq for Option<&str> {
    fn eq_ignore_ascii_case_opt(self, other: Self) -> bool {
        match (self, other) {
            (Some(a), Some(b)) => a.eq_ignore_ascii_case(b),
            (None, None) => true,
            _ => false,
        }
    }
}

fn effective_port(uri: &Uri) -> u16 {
    if let Some(p) = uri.port_u16() {
        return p;
    }
    match uri.scheme_str() {
        Some("https") => 443,
        _ => 80,
    }
}

pub fn resolve_redirect_uri(base: &Uri, location: &str) -> Result<Uri, String> {
    if let Ok(parsed) = location.parse::<Uri>() {
        if parsed.scheme().is_some() && parsed.authority().is_some() {
            return Ok(parsed);
        }
    }

    let scheme = base
        .scheme_str()
        .ok_or_else(|| "base URI has no scheme".to_owned())?;
    let authority = base
        .authority()
        .ok_or_else(|| "base URI has no authority".to_owned())?
        .as_str();

    if location.starts_with("//") {
        return format!("{scheme}:{location}")
            .parse::<Uri>()
            .map_err(|e| format!("invalid protocol-relative Location: {e}"));
    }

    let resolved_path = if location.starts_with('/') {
        location.to_owned()
    } else {
        let base_path = base.path();
        let prefix = match base_path.rfind('/') {
            Some(idx) => &base_path[..=idx],
            None => "/",
        };
        format!("{prefix}{location}")
    };

    format!("{scheme}://{authority}{resolved_path}")
        .parse::<Uri>()
        .map_err(|e| format!("invalid relative Location '{location}': {e}"))
}

pub fn spawn_send_task(
    client_ref: &RfHyperClient,
    input: OwnedRequestInput,
    callback: RfSendCallback,
    user_handle: u64,
) -> u64 {
    let (op_id, cancel_rx) = client_ref.inflight.register();
    let inner = client_ref.client.clone();
    let settings = client_ref.settings.clone();
    let inflight = client_ref.inflight.clone();

    client_ref.rt.spawn(async move {
        let outcome = tokio::select! {
            biased;
            _ = cancel_rx => Err((RF_ERR_CANCELLED, "request cancelled".to_owned())),
            res = execute_send(inner, settings, input) => res,
        };

        inflight.complete(op_id);

        match outcome {
            Ok(resp_box) => {
                let status = resp_box.status_code;
                let ptr = Box::into_raw(resp_box) as *mut c_void;
                callback(user_handle, status, RF_OK, ptr, std::ptr::null(), 0);
            }
            Err((code, msg)) => {
                let bytes = msg.as_bytes();
                callback(
                    user_handle,
                    0,
                    code,
                    std::ptr::null_mut(),
                    bytes.as_ptr(),
                    bytes.len(),
                );
            }
        }
    });

    op_id
}

pub fn spawn_body_read_task(
    client_ref: &RfHyperClient,
    stream: Arc<tokio::sync::Mutex<StreamBodyState>>,
    dst_ptr: usize,
    dst_len: usize,
    callback: RfBodyReadCallback,
    user_handle: u64,
) -> u64 {
    let (op_id, cancel_rx) = client_ref.inflight.register();
    let inflight = client_ref.inflight.clone();

    client_ref.rt.spawn(async move {
        let outcome = tokio::select! {
            biased;
            _ = cancel_rx => Err((RF_ERR_CANCELLED, "body read cancelled".to_owned())),
            res = execute_body_read(stream, dst_ptr, dst_len) => res,
        };

        inflight.complete(op_id);

        match outcome {
            Ok(n) => {
                callback(user_handle, n, RF_OK, std::ptr::null(), 0);
            }
            Err((code, msg)) => {
                let bytes = msg.as_bytes();
                callback(user_handle, 0, code, bytes.as_ptr(), bytes.len());
            }
        }
    });

    op_id
}
