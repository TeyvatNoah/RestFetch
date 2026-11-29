use std::collections::HashMap;
use std::ffi::c_void;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use bytes::Bytes;
use http::header::{HeaderName, HeaderValue};
use http::{HeaderMap, Method, StatusCode, Version};
use http_body_util::BodyExt;
use tokio::runtime::Runtime;
use tokio::sync::oneshot;
use wreq::{Client, Proxy, Response, redirect};
use wreq_util::{Emulation, Platform, Profile};

use crate::abi::*;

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

pub struct RfImpClient {
    pub rt: Runtime,
    pub client: Client,
    pub inflight: Arc<InflightRegistry>,
}

pub struct StreamBodyState {
    pub response: Response,
    pub pending: Bytes,
    pub eof: bool,
}

pub struct RfImpResponse {
    pub status_code: u16,
    pub http_version: u8,
    pub is_streaming: bool,
    pub body_bytes: Bytes,
    pub _headers_storage: Box<[u8]>,
    pub headers: Box<[RfImpHeader]>,
    pub stream: Option<Arc<tokio::sync::Mutex<StreamBodyState>>>,
}

impl RfImpResponse {
    fn from_parts(
        status: StatusCode,
        version: Version,
        header_map: &HeaderMap,
        body_bytes: Bytes,
        stream: Option<Response>,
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

        let storage = storage_vec.into_boxed_slice();
        let base_ptr = storage.as_ptr();
        let mut headers_vec = Vec::with_capacity(offsets.len());
        for (k_off, k_len, v_off, v_len) in offsets {
            headers_vec.push(RfImpHeader {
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
        let stream_arc = stream.map(|response| {
            Arc::new(tokio::sync::Mutex::new(StreamBodyState {
                response,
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

    pub fn view(&self) -> RfImpResponseView {
        RfImpResponseView {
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

pub fn parse_emulation(
    profile_str: Option<&str>,
    platform_str: Option<&str>,
    emulate_http2: bool,
    emulate_headers: bool,
) -> Result<Option<Emulation>, String> {
    let Some(raw_profile) = profile_str.map(str::trim).filter(|s| !s.is_empty()) else {
        return Ok(None);
    };

    if raw_profile.eq_ignore_ascii_case("random") {
        return Ok(Some(Emulation::random()));
    }
    if raw_profile.eq_ignore_ascii_case("weighted_random") {
        return Ok(Some(Emulation::weighted_random()));
    }

    let profile_json = serde_json::to_string(&raw_profile.to_ascii_lowercase())
        .map_err(|e| format!("failed encoding profile '{raw_profile}': {e}"))?;
    let profile: Profile = serde_json::from_str(&profile_json)
        .map_err(|_| format!("unknown browser emulation profile '{raw_profile}'"))?;

    let platform = if let Some(raw_plat) = platform_str.map(str::trim).filter(|s| !s.is_empty()) {
        let plat_json = serde_json::to_string(&raw_plat.to_ascii_lowercase())
            .map_err(|e| format!("failed encoding platform '{raw_plat}': {e}"))?;
        serde_json::from_str::<Platform>(&plat_json)
            .map_err(|_| format!("unknown emulation platform '{raw_plat}'"))?
    } else {
        Platform::default()
    };

    Ok(Some(
        Emulation::builder()
            .profile(profile)
            .platform(platform)
            .http2(emulate_http2)
            .headers(emulate_headers)
            .build(),
    ))
}

unsafe fn read_opt_str<'a>(ptr: *const u8, len: usize) -> Result<Option<&'a str>, String> {
    if ptr.is_null() || len == 0 {
        return Ok(None);
    }
    let slice = unsafe { std::slice::from_raw_parts(ptr, len) };
    std::str::from_utf8(slice)
        .map(Some)
        .map_err(|e| format!("invalid UTF-8 config string: {e}"))
}

pub fn create_client(cfg: &RfImpClientConfig) -> Result<RfImpClient, String> {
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
        .thread_name("rf-imp-worker")
        .build()
        .map_err(|e| format!("failed to create Tokio runtime: {e}"))?;

    let profile_str = unsafe { read_opt_str(cfg.profile_ptr, cfg.profile_len)? };
    let platform_str = unsafe { read_opt_str(cfg.platform_ptr, cfg.platform_len)? };
    let proxy_str = unsafe { read_opt_str(cfg.proxy_url_ptr, cfg.proxy_url_len)? };
    let ua_str = unsafe { read_opt_str(cfg.user_agent_ptr, cfg.user_agent_len)? };

    let mut builder = Client::builder();

    if let Some(emulation) = parse_emulation(
        profile_str,
        platform_str,
        cfg.emulate_http2 != 0,
        cfg.emulate_headers != 0,
    )? {
        builder = builder.emulation(emulation);
    }

    match cfg.http_version_mode {
        RF_HTTP_VERSION_1_ONLY => {
            builder = builder.http1_only();
        }
        RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE => {
            builder = builder.http2_only();
        }
        RF_HTTP_VERSION_AUTO | _ => {}
    }

    let auto_decomp = cfg.auto_decompress != 0;
    builder = builder
        .gzip(auto_decomp)
        .deflate(auto_decomp)
        .brotli(auto_decomp)
        .zstd(auto_decomp);

    if cfg.follow_redirects != 0 {
        let max_redirs = if cfg.max_redirects > 0 {
            cfg.max_redirects as usize
        } else {
            10
        };
        builder = builder.redirect(redirect::Policy::limited(max_redirs));
    } else {
        builder = builder.redirect(redirect::Policy::none());
    }

    if cfg.danger_accept_invalid_certs != 0 {
        builder = builder.tls_cert_verification(false);
    }

    if cfg.enable_cookie_store != 0 {
        builder = builder.cookie_store(true);
    }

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
    builder = builder
        .pool_max_idle_per_host(pool_max_idle)
        .pool_idle_timeout(Duration::from_millis(pool_idle_ms));

    if cfg.connect_timeout_ms > 0 {
        builder = builder.connect_timeout(Duration::from_millis(cfg.connect_timeout_ms));
    }

    if let Some(proxy_url) = proxy_str {
        let proxy = Proxy::all(proxy_url)
            .map_err(|e| format!("invalid proxy URL '{proxy_url}': {e}"))?;
        builder = builder.proxy(proxy);
    }

    if let Some(ua) = ua_str {
        builder = builder.user_agent(ua);
    }

    let client = builder
        .build()
        .map_err(|e| format!("failed to build wreq client: {e}"))?;

    Ok(RfImpClient {
        rt,
        client,
        inflight: Arc::new(InflightRegistry::new()),
    })
}

pub struct OwnedRequestInput {
    pub method: Method,
    pub url: String,
    pub headers: Vec<(HeaderName, HeaderValue)>,
    pub body: Bytes,
    pub stream_mode: bool,
    pub timeout_ms: u64,
}

async fn execute_send(
    client: Client,
    input: OwnedRequestInput,
) -> Result<Box<RfImpResponse>, (i32, String)> {
    let mut req = client.request(input.method, &input.url);
    for (k, v) in input.headers {
        req = req.header(k, v);
    }
    if !input.body.is_empty() {
        req = req.body(input.body);
    }
    if input.timeout_ms > 0 {
        req = req.timeout(Duration::from_millis(input.timeout_ms));
    }

    let resp = req.send().await.map_err(classify_wreq_error)?;
    let status = resp.status();
    let version = resp.version();
    let headers = resp.headers().clone();

    if input.stream_mode {
        return Ok(Box::new(RfImpResponse::from_parts(
            status,
            version,
            &headers,
            Bytes::new(),
            Some(resp),
        )));
    }

    let body_bytes = resp.bytes().await.map_err(classify_wreq_error)?;
    Ok(Box::new(RfImpResponse::from_parts(
        status,
        version,
        &headers,
        body_bytes,
        None,
    )))
}

async fn execute_body_read(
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
        match state.response.frame().await {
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
                return Err(classify_wreq_error(e));
            }
            None => {
                state.eof = true;
                return Ok(0);
            }
        }
    }
}

fn classify_wreq_error(e: wreq::Error) -> (i32, String) {
    let msg = e.to_string();
    let code = if e.is_timeout() {
        RF_ERR_TIMEOUT
    } else if e.is_redirect() {
        RF_ERR_REDIRECT
    } else if e.is_decode() {
        RF_ERR_DECOMPRESS
    } else if e.is_connect() {
        if msg.contains("tls") || msg.contains("TLS") || msg.contains("SSL") || msg.contains("certificate") {
            RF_ERR_TLS
        } else {
            RF_ERR_CONNECT
        }
    } else {
        RF_ERR_HTTP
    };
    (code, msg)
}

pub fn spawn_send_task(
    client_ref: &RfImpClient,
    input: OwnedRequestInput,
    callback: RfSendCallback,
    user_handle: u64,
) -> u64 {
    let (op_id, cancel_rx) = client_ref.inflight.register();
    let inner = client_ref.client.clone();
    let inflight = client_ref.inflight.clone();

    client_ref.rt.spawn(async move {
        let outcome = tokio::select! {
            biased;
            _ = cancel_rx => Err((RF_ERR_CANCELLED, "request cancelled".to_owned())),
            res = execute_send(inner, input) => res,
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
    client_ref: &RfImpClient,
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
