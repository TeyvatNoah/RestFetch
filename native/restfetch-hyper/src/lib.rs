mod abi;
#[cfg(feature = "bench-server")]
mod bench_server;
mod client;
mod decompress;
mod proxy;
mod tls;

use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};

use bytes::Bytes;
use http::header::{HeaderName, HeaderValue};
use http::{Method, Uri};

use crate::abi::*;
use crate::client::{
    OwnedRequestInput, RfHyperClient, RfHyperResponse, create_client, spawn_body_read_task,
    spawn_send_task,
};

#[unsafe(no_mangle)]
pub extern "C" fn rf_hyper_abi_version() -> u32 {
    RF_HYPER_ABI_VERSION
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_client_create(
    config_ptr: *const RfHyperClientConfig,
    err_buf: *mut u8,
    err_cap: usize,
) -> *mut c_void {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if config_ptr.is_null() {
            write_err_buf(err_buf, err_cap, "config_ptr is null");
            return std::ptr::null_mut();
        }
        let cfg = unsafe { &*config_ptr };
        let expected_size = std::mem::size_of::<RfHyperClientConfig>() as u32;
        if cfg.struct_size != expected_size {
            write_err_buf(
                err_buf,
                err_cap,
                &format!(
                    "RfHyperClientConfig size mismatch: expected {expected_size}, got {}",
                    cfg.struct_size
                ),
            );
            return std::ptr::null_mut();
        }

        match create_client(cfg) {
            Ok(client) => Box::into_raw(Box::new(client)) as *mut c_void,
            Err(msg) => {
                write_err_buf(err_buf, err_cap, &msg);
                std::ptr::null_mut()
            }
        }
    }));

    result.unwrap_or_else(|_| {
        write_err_buf(err_buf, err_cap, "panic in rf_hyper_client_create");
        std::ptr::null_mut()
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_client_destroy(client_ptr: *mut c_void) {
    if client_ptr.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let client = unsafe { Box::from_raw(client_ptr as *mut RfHyperClient) };
        client.inflight.cancel_all();
        client.rt.shutdown_timeout(std::time::Duration::from_secs(2));
    }));
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_send(
    client_ptr: *mut c_void,
    req_ptr: *const RfHyperRequest,
    op_id_out: *mut u64,
    callback: RfSendCallback,
    user_handle: u64,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if client_ptr.is_null() || req_ptr.is_null() {
            return RF_ERR_INVALID_ARG;
        }

        let client_ref = unsafe { &*(client_ptr as *const RfHyperClient) };
        let req = unsafe { &*req_ptr };

        if req.method_ptr.is_null() || req.method_len == 0 || req.url_ptr.is_null() || req.url_len == 0 {
            return RF_ERR_INVALID_ARG;
        }

        let method_slice = unsafe { std::slice::from_raw_parts(req.method_ptr, req.method_len) };
        let Ok(method) = Method::from_bytes(method_slice) else {
            return RF_ERR_INVALID_ARG;
        };

        let url_slice = unsafe { std::slice::from_raw_parts(req.url_ptr, req.url_len) };
        let Ok(uri) = Uri::try_from(url_slice) else {
            return RF_ERR_INVALID_ARG;
        };

        let mut headers = Vec::with_capacity(req.headers_count);
        if req.headers_count > 0 {
            if req.headers_ptr.is_null() {
                return RF_ERR_INVALID_ARG;
            }
            let raw_headers = unsafe { std::slice::from_raw_parts(req.headers_ptr, req.headers_count) };
            for h in raw_headers {
                if h.name_ptr.is_null() || h.name_len == 0 {
                    return RF_ERR_INVALID_ARG;
                }
                let name_slice = unsafe { std::slice::from_raw_parts(h.name_ptr, h.name_len) };
                let val_slice = if h.value_ptr.is_null() || h.value_len == 0 {
                    &[][..]
                } else {
                    unsafe { std::slice::from_raw_parts(h.value_ptr, h.value_len) }
                };
                let Ok(name) = HeaderName::from_bytes(name_slice) else {
                    return RF_ERR_INVALID_ARG;
                };
                let Ok(val) = HeaderValue::from_bytes(val_slice) else {
                    return RF_ERR_INVALID_ARG;
                };
                headers.push((name, val));
            }
        }

        let body = if !req.body_ptr.is_null() && req.body_len > 0 {
            let slice = unsafe { std::slice::from_raw_parts(req.body_ptr, req.body_len) };
            Bytes::copy_from_slice(slice)
        } else {
            Bytes::new()
        };

        let input = OwnedRequestInput {
            method,
            uri,
            headers,
            body,
            stream_mode: req.stream_mode != 0,
            timeout_ms: req.timeout_ms,
        };

        let op_id = spawn_send_task(client_ref, input, callback, user_handle);
        if !op_id_out.is_null() {
            unsafe {
                *op_id_out = op_id;
            }
        }

        RF_OK
    }));

    result.unwrap_or(RF_ERR_PANIC)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_cancel(client_ptr: *mut c_void, op_id: u64) -> i32 {
    if client_ptr.is_null() || op_id == 0 {
        return RF_ERR_INVALID_ARG;
    }

    let result = catch_unwind(AssertUnwindSafe(|| {
        let client_ref = unsafe { &*(client_ptr as *const RfHyperClient) };
        if client_ref.inflight.cancel(op_id) {
            1
        } else {
            0
        }
    }));

    result.unwrap_or(RF_ERR_PANIC)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_response_view(
    resp_ptr: *const c_void,
    view_out: *mut RfHyperResponseView,
) -> i32 {
    if resp_ptr.is_null() || view_out.is_null() {
        return RF_ERR_INVALID_ARG;
    }

    let result = catch_unwind(AssertUnwindSafe(|| {
        let resp = unsafe { &*(resp_ptr as *const RfHyperResponse) };
        unsafe {
            *view_out = resp.view();
        }
        RF_OK
    }));

    result.unwrap_or(RF_ERR_PANIC)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_body_read(
    client_ptr: *mut c_void,
    resp_ptr: *mut c_void,
    dst_ptr: *mut u8,
    dst_len: usize,
    op_id_out: *mut u64,
    callback: RfBodyReadCallback,
    user_handle: u64,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if client_ptr.is_null() || resp_ptr.is_null() || (dst_len > 0 && dst_ptr.is_null()) {
            return RF_ERR_INVALID_ARG;
        }

        let client_ref = unsafe { &*(client_ptr as *const RfHyperClient) };
        let resp = unsafe { &*(resp_ptr as *const RfHyperResponse) };
        let Some(ref stream) = resp.stream else {
            return RF_ERR_INVALID_ARG;
        };

        let op_id = spawn_body_read_task(
            client_ref,
            stream.clone(),
            dst_ptr as usize,
            dst_len,
            callback,
            user_handle,
        );
        if !op_id_out.is_null() {
            unsafe {
                *op_id_out = op_id;
            }
        }

        RF_OK
    }));

    result.unwrap_or(RF_ERR_PANIC)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_hyper_response_free(resp_ptr: *mut c_void) {
    if resp_ptr.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let _ = unsafe { Box::from_raw(resp_ptr as *mut RfHyperResponse) };
    }));
}

#[cfg(feature = "bench-server")]
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_bench_server_start(port_out: *mut u16) -> *mut c_void {
    let result = catch_unwind(AssertUnwindSafe(|| match bench_server::start_bench_server() {
        Ok(srv) => {
            if !port_out.is_null() {
                unsafe {
                    *port_out = srv.port;
                }
            }
            Box::into_raw(Box::new(srv)) as *mut c_void
        }
        Err(_) => std::ptr::null_mut(),
    }));

    result.unwrap_or(std::ptr::null_mut())
}

#[cfg(feature = "bench-server")]
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_bench_server_stop(server_ptr: *mut c_void) {
    if server_ptr.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let mut srv = unsafe { Box::from_raw(server_ptr as *mut bench_server::RfBenchServer) };
        if let Some(tx) = srv.shutdown_tx.take() {
            let _ = tx.send(());
        }
        srv.rt.shutdown_timeout(std::time::Duration::from_secs(2));
    }));
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    #[test]
    fn decompress_gzip_and_identity() {
        let plain = b"hello restfetch hyper";
        let mut enc = flate2::write::GzEncoder::new(Vec::new(), flate2::Compression::default());
        enc.write_all(plain).unwrap();
        let gz_bytes = Bytes::from(enc.finish().unwrap());

        let decoded = decompress::maybe_decompress(Some("gzip"), &gz_bytes)
            .unwrap()
            .unwrap();
        assert_eq!(decoded.as_ref(), plain);

        assert!(decompress::maybe_decompress(None, &gz_bytes).unwrap().is_none());
    }

    #[test]
    fn resolve_relative_and_absolute_redirects() {
        let base: Uri = "https://api.example.com/v1/items/list".parse().unwrap();
        assert_eq!(
            client::resolve_redirect_uri(&base, "/v2/items").unwrap().to_string(),
            "https://api.example.com/v2/items"
        );
        assert_eq!(
            client::resolve_redirect_uri(&base, "detail").unwrap().to_string(),
            "https://api.example.com/v1/items/detail"
        );
        assert_eq!(
            client::resolve_redirect_uri(&base, "https://other.test/ok").unwrap().to_string(),
            "https://other.test/ok"
        );
    }

    #[test]
    fn create_client_http1_and_auto() {
        for mode in [RF_HTTP_VERSION_AUTO, RF_HTTP_VERSION_1_ONLY, RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE] {
            let cfg = RfHyperClientConfig {
                struct_size: std::mem::size_of::<RfHyperClientConfig>() as u32,
                http_version_mode: mode,
                auto_decompress: 1,
                follow_redirects: 1,
                max_redirects: 10,
                danger_accept_invalid_certs: 0,
                _reserved0: 0,
                _reserved1: 0,
                pool_max_idle_per_host: 16,
                pool_idle_timeout_ms: 30_000,
                connect_timeout_ms: 5_000,
                worker_threads: 2,
                _reserved2: 0,
                proxy_url_ptr: std::ptr::null(),
                proxy_url_len: 0,
                user_agent_ptr: std::ptr::null(),
                user_agent_len: 0,
            };
            let _client = client::create_client(&cfg).expect("create_client");
        }
    }
}
