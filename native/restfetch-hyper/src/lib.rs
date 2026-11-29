use std::ffi::c_void;
use std::net::{IpAddr, Ipv4Addr, SocketAddr};
use std::panic::{self, AssertUnwindSafe};
use std::ptr;
use std::slice;
use std::sync::Arc;
use std::time::Duration;

use bytes::Bytes;
use http::header::{HeaderName, HeaderValue};
use http::{Method, Request, Response, StatusCode, Uri};
use http_body_util::{BodyExt, Full};
use hyper::body::Incoming;
use hyper::service::service_fn;
use hyper_util::client::legacy::connect::HttpConnector;
use hyper_util::client::legacy::Client;
use hyper_util::rt::{TokioExecutor, TokioIo};
use hyper_util::server::conn::auto::Builder as AutoServerBuilder;
use tokio::net::TcpListener;
use tokio::runtime::{Builder as RtBuilder, Runtime};
use tokio::sync::oneshot;

#[repr(C)]
pub struct RfHeader {
    pub name_ptr: *const u8,
    pub name_len: usize,
    pub value_ptr: *const u8,
    pub value_len: usize,
}

pub type RfCompletionCallback = extern "C" fn(
    user_state: *mut c_void,
    status_code: u16,
    body_ptr: *const u8,
    body_len: usize,
    response_handle: *mut c_void,
);

struct SendPtr(*mut c_void);
unsafe impl Send for SendPtr {}

pub struct RfHyperClient {
    rt: Runtime,
    client: Client<HttpConnector, Full<Bytes>>,
}

pub struct RfHyperResponse {
    _bytes: Bytes,
}

pub struct RfBenchServer {
    rt: Runtime,
    shutdown_tx: Option<oneshot::Sender<()>>,
    port: u16,
}

fn map_method(code: u8) -> Method {
    match code {
        0 => Method::GET,
        1 => Method::POST,
        2 => Method::PUT,
        3 => Method::DELETE,
        4 => Method::PATCH,
        5 => Method::HEAD,
        6 => Method::OPTIONS,
        _ => Method::GET,
    }
}

#[unsafe(no_mangle)]
pub extern "C" fn rf_hyper_client_create(worker_threads: u32, http2_only: u8) -> *mut RfHyperClient {
    let result = panic::catch_unwind(|| {
        let mut rt_builder = RtBuilder::new_multi_thread();
        rt_builder.enable_all();
        if worker_threads > 0 {
            rt_builder.worker_threads(worker_threads as usize);
        }
        let rt = rt_builder.build().ok()?;

        let mut connector = HttpConnector::new();
        connector.set_nodelay(true);
        connector.set_keepalive(Some(Duration::from_secs(60)));
        connector.enforce_http(false);

        let mut client_builder = Client::builder(TokioExecutor::new());
        client_builder
            .pool_idle_timeout(Duration::from_secs(90))
            .pool_max_idle_per_host(128);
        if http2_only != 0 {
            client_builder.http2_only(true);
        }

        let client = client_builder.build(connector);
        Some(Box::into_raw(Box::new(RfHyperClient { rt, client })))
    });

    match result {
        Ok(Some(ptr)) => ptr,
        _ => ptr::null_mut(),
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_client_destroy(client: *mut RfHyperClient) {
    if client.is_null() {
        return;
    }
    let _ = panic::catch_unwind(AssertUnwindSafe(|| {
        let boxed = unsafe { Box::from_raw(client) };
        boxed.rt.shutdown_timeout(Duration::from_secs(1));
    }));
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_send(
    client: *const RfHyperClient,
    method_code: u8,
    url_ptr: *const u8,
    url_len: usize,
    headers_ptr: *const RfHeader,
    headers_len: usize,
    body_ptr: *const u8,
    body_len: usize,
    callback: RfCompletionCallback,
    user_state: *mut c_void,
) -> i32 {
    if client.is_null() || url_ptr.is_null() || url_len == 0 {
        return -1;
    }

    let result = panic::catch_unwind(AssertUnwindSafe(|| -> Result<(), &'static str> {
        let client_ref = unsafe { &*client };
        let url_bytes = unsafe { slice::from_raw_parts(url_ptr, url_len) };
        let uri = Uri::try_from(url_bytes).map_err(|_| "invalid URI")?;

        let mut req_builder = Request::builder().method(map_method(method_code)).uri(uri);

        if !headers_ptr.is_null() && headers_len > 0 {
            let headers_slice = unsafe { slice::from_raw_parts(headers_ptr, headers_len) };
            let headers_map = req_builder.headers_mut().ok_or("header map unavailable")?;
            for h in headers_slice {
                if h.name_ptr.is_null() || h.name_len == 0 {
                    continue;
                }
                let name_bytes = unsafe { slice::from_raw_parts(h.name_ptr, h.name_len) };
                let val_bytes = if h.value_ptr.is_null() || h.value_len == 0 {
                    &[]
                } else {
                    unsafe { slice::from_raw_parts(h.value_ptr, h.value_len) }
                };
                if let (Ok(name), Ok(val)) = (
                    HeaderName::from_bytes(name_bytes),
                    HeaderValue::from_bytes(val_bytes),
                ) {
                    headers_map.append(name, val);
                }
            }
        }

        let body_bytes = if !body_ptr.is_null() && body_len > 0 {
            Bytes::copy_from_slice(unsafe { slice::from_raw_parts(body_ptr, body_len) })
        } else {
            Bytes::new()
        };

        let request = req_builder
            .body(Full::new(body_bytes))
            .map_err(|_| "failed to build request")?;

        let hyper_client = client_ref.client.clone();
        let state = SendPtr(user_state);

        client_ref.rt.spawn(async move {
            let state = state;
            match hyper_client.request(request).await {
                Ok(resp) => {
                    let status = resp.status().as_u16();
                    match resp.into_body().collect().await {
                        Ok(collected) => {
                            let bytes = collected.to_bytes();
                            let ptr = bytes.as_ptr();
                            let len = bytes.len();
                            let handle =
                                Box::into_raw(Box::new(RfHyperResponse { _bytes: bytes })) as *mut c_void;
                            callback(state.0, status, ptr, len, handle);
                        }
                        Err(err) => {
                            let msg = err.to_string();
                            callback(state.0, 0, msg.as_ptr(), msg.len(), ptr::null_mut());
                        }
                    }
                }
                Err(err) => {
                    let msg = err.to_string();
                    callback(state.0, 0, msg.as_ptr(), msg.len(), ptr::null_mut());
                }
            }
        });

        Ok(())
    }));

    match result {
        Ok(Ok(())) => 0,
        _ => -2,
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_response_free(response_handle: *mut c_void) {
    if response_handle.is_null() {
        return;
    }
    let _ = panic::catch_unwind(AssertUnwindSafe(|| {
        let _ = unsafe { Box::from_raw(response_handle as *mut RfHyperResponse) };
    }));
}

// ============================================================================
// Neutral native loopback benchmark server (HTTP/1.1 keep-alive + HTTP/2 h2c)
// Runs on its own Tokio runtime so .NET [MemoryDiagnoser] measures 100% pure
// client-side managed allocations without server noise.
// ============================================================================

static SMALL_USER_JSON: &[u8] =
    br#"{"id":114514,"age":25,"name":"restfetch-benchmark-user"}"#;

fn build_large_users_json(count: usize) -> Bytes {
    let mut s = String::with_capacity(count * 72 + 2);
    s.push('[');
    for i in 0..count {
        if i > 0 {
            s.push(',');
        }
        s.push_str(r#"{"id":"#);
        s.push_str(&i.to_string());
        s.push_str(r#","age":25,"name":"restfetch-benchmark-user-payload-"#);
        s.push_str(&i.to_string());
        s.push_str(r#""}"#);
    }
    s.push(']');
    Bytes::from(s)
}

#[unsafe(no_mangle)]
pub extern "C" fn rf_bench_server_start(out_port: *mut u16) -> *mut RfBenchServer {
    if out_port.is_null() {
        return ptr::null_mut();
    }

    let result = panic::catch_unwind(AssertUnwindSafe(|| {
        let rt = RtBuilder::new_multi_thread()
            .worker_threads(2)
            .enable_all()
            .build()
            .ok()?;

        let large_json = Arc::new(build_large_users_json(800)); // ~58 KB JSON array
        let (shutdown_tx, mut shutdown_rx) = oneshot::channel::<()>();

        let port = rt.block_on(async {
            let addr = SocketAddr::new(IpAddr::V4(Ipv4Addr::LOCALHOST), 0);
            let listener = TcpListener::bind(addr).await.ok()?;
            let bound_port = listener.local_addr().ok()?.port();

            let large_clone = Arc::clone(&large_json);
            tokio::spawn(async move {
                loop {
                    tokio::select! {
                        _ = &mut shutdown_rx => break,
                        accept_res = listener.accept() => {
                            let Ok((stream, _)) = accept_res else { break; };
                            let _ = stream.set_nodelay(true);
                            let io = TokioIo::new(stream);
                            let large_for_conn = Arc::clone(&large_clone);

                            tokio::spawn(async move {
                                let service = service_fn(move |req: Request<Incoming>| {
                                    let large_for_req = Arc::clone(&large_for_conn);
                                    async move {
                                        let path = req.uri().path().to_owned();
                                        // Drain request body on POST/PUT so keep-alive connection stays clean
                                        let _ = req.into_body().collect().await;

                                        let body = if path == "/large" {
                                            (*large_for_req).clone()
                                        } else {
                                            Bytes::from_static(SMALL_USER_JSON)
                                        };

                                        let resp = Response::builder()
                                            .status(StatusCode::OK)
                                            .header("content-type", "application/json; charset=utf-8")
                                            .body(Full::new(body))
                                            .unwrap();
                                        Ok::<_, std::convert::Infallible>(resp)
                                    }
                                });

                                let _ = AutoServerBuilder::new(TokioExecutor::new())
                                    .serve_connection(io, service)
                                    .await;
                            });
                        }
                    }
                }
            });

            Some(bound_port)
        })?;

        unsafe { *out_port = port };
        Some(Box::into_raw(Box::new(RfBenchServer {
            rt,
            shutdown_tx: Some(shutdown_tx),
            port,
        })))
    }));

    match result {
        Ok(Some(ptr)) => ptr,
        _ => ptr::null_mut(),
    }
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_bench_server_stop(server: *mut RfBenchServer) {
    if server.is_null() {
        return;
    }
    let _ = panic::catch_unwind(AssertUnwindSafe(|| {
        let mut boxed = unsafe { Box::from_raw(server) };
        if let Some(tx) = boxed.shutdown_tx.take() {
            let _ = tx.send(());
        }
        let _ = boxed.port;
        boxed.rt.shutdown_timeout(Duration::from_secs(1));
    }));
}
