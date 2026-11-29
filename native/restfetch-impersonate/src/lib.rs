mod abi;
mod client;

use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};

use bytes::Bytes;
use http::Method;
use http::header::{HeaderName, HeaderValue};

use crate::abi::*;
use crate::client::{
    OwnedRequestInput, RfImpClient, RfImpResponse, create_client, spawn_body_read_task,
    spawn_send_task,
};

#[unsafe(no_mangle)]
pub extern "C" fn rf_imp_abi_version() -> u32 {
    RF_IMP_ABI_VERSION
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_imp_client_create(
    config_ptr: *const RfImpClientConfig,
    err_buf: *mut u8,
    err_cap: usize,
) -> *mut c_void {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if config_ptr.is_null() {
            write_err_buf(err_buf, err_cap, "config_ptr is null");
            return std::ptr::null_mut();
        }
        let cfg = unsafe { &*config_ptr };
        let expected_size = std::mem::size_of::<RfImpClientConfig>() as u32;
        if cfg.struct_size != expected_size {
            write_err_buf(
                err_buf,
                err_cap,
                &format!(
                    "RfImpClientConfig size mismatch: expected {expected_size}, got {}",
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

    result.unwrap_or_else(|payload| {
        let msg = payload
            .downcast_ref::<&str>()
            .copied()
            .or_else(|| payload.downcast_ref::<String>().map(String::as_str))
            .unwrap_or("panic in rf_imp_client_create");
        write_err_buf(err_buf, err_cap, msg);
        std::ptr::null_mut()
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_imp_client_destroy(client_ptr: *mut c_void) {
    if client_ptr.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let client = unsafe { Box::from_raw(client_ptr as *mut RfImpClient) };
        client.inflight.cancel_all();
        client.rt.shutdown_timeout(std::time::Duration::from_secs(2));
    }));
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_imp_send(
    client_ptr: *mut c_void,
    req_ptr: *const RfImpRequest,
    op_id_out: *mut u64,
    callback: RfSendCallback,
    user_handle: u64,
) -> i32 {
    let result = catch_unwind(AssertUnwindSafe(|| {
        if client_ptr.is_null() || req_ptr.is_null() {
            return RF_ERR_INVALID_ARG;
        }

        let client_ref = unsafe { &*(client_ptr as *const RfImpClient) };
        let req = unsafe { &*req_ptr };

        if req.method_ptr.is_null() || req.method_len == 0 || req.url_ptr.is_null() || req.url_len == 0 {
            return RF_ERR_INVALID_ARG;
        }

        let method_slice = unsafe { std::slice::from_raw_parts(req.method_ptr, req.method_len) };
        let Ok(method) = Method::from_bytes(method_slice) else {
            return RF_ERR_INVALID_ARG;
        };

        let url_slice = unsafe { std::slice::from_raw_parts(req.url_ptr, req.url_len) };
        let Ok(url) = std::str::from_utf8(url_slice).map(str::to_owned) else {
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
            url,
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
pub unsafe extern "C" fn rf_imp_cancel(client_ptr: *mut c_void, op_id: u64) -> i32 {
    if client_ptr.is_null() || op_id == 0 {
        return RF_ERR_INVALID_ARG;
    }

    let result = catch_unwind(AssertUnwindSafe(|| {
        let client_ref = unsafe { &*(client_ptr as *const RfImpClient) };
        if client_ref.inflight.cancel(op_id) { 1 } else { 0 }
    }));

    result.unwrap_or(RF_ERR_PANIC)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_imp_response_view(
    resp_ptr: *const c_void,
    view_out: *mut RfImpResponseView,
) -> i32 {
    if resp_ptr.is_null() || view_out.is_null() {
        return RF_ERR_INVALID_ARG;
    }

    let result = catch_unwind(AssertUnwindSafe(|| {
        let resp = unsafe { &*(resp_ptr as *const RfImpResponse) };
        unsafe {
            *view_out = resp.view();
        }
        RF_OK
    }));

    result.unwrap_or(RF_ERR_PANIC)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rf_imp_body_read(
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

        let client_ref = unsafe { &*(client_ptr as *const RfImpClient) };
        let resp = unsafe { &*(resp_ptr as *const RfImpResponse) };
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
pub unsafe extern "C" fn rf_imp_response_free(resp_ptr: *mut c_void) {
    if resp_ptr.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| {
        let _ = unsafe { Box::from_raw(resp_ptr as *mut RfImpResponse) };
    }));
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_emulation_profiles_and_platforms() {
        assert!(client::parse_emulation(None, None, true, true).unwrap().is_none());
        assert!(client::parse_emulation(Some("chrome_149"), Some("windows"), true, true).unwrap().is_some());
        assert!(client::parse_emulation(Some("firefox_151"), Some("linux"), true, true).unwrap().is_some());
        assert!(client::parse_emulation(Some("safari_26.4"), Some("macos"), true, true).unwrap().is_some());
        assert!(client::parse_emulation(Some("edge_148"), Some("windows"), true, true).unwrap().is_some());
        assert!(client::parse_emulation(Some("random"), None, true, true).unwrap().is_some());
        assert!(client::parse_emulation(Some("weighted_random"), None, true, true).unwrap().is_some());
        assert!(client::parse_emulation(Some("nonexistent_browser"), None, true, true).is_err());
    }

    #[test]
    fn create_emulated_client_smoke() {
        let profile = b"chrome_149";
        let platform = b"windows";
        let cfg = RfImpClientConfig {
            struct_size: std::mem::size_of::<RfImpClientConfig>() as u32,
            http_version_mode: RF_HTTP_VERSION_AUTO,
            auto_decompress: 1,
            follow_redirects: 1,
            max_redirects: 10,
            danger_accept_invalid_certs: 0,
            enable_cookie_store: 1,
            emulate_http2: 1,
            emulate_headers: 1,
            pool_max_idle_per_host: 32,
            pool_idle_timeout_ms: 60_000,
            connect_timeout_ms: 5_000,
            worker_threads: 2,
            _reserved: 0,
            profile_ptr: profile.as_ptr(),
            profile_len: profile.len(),
            platform_ptr: platform.as_ptr(),
            platform_len: platform.len(),
            proxy_url_ptr: std::ptr::null(),
            proxy_url_len: 0,
            user_agent_ptr: std::ptr::null(),
            user_agent_len: 0,
        };
        let _client = client::create_client(&cfg).expect("create emulated wreq client");
    }
}
