use std::ffi::c_void;

pub const RF_HYPER_ABI_VERSION: u32 = 1;

pub const RF_OK: i32 = 0;
pub const RF_ERR_INVALID_ARG: i32 = -1;
pub const RF_ERR_CANCELLED: i32 = -2;
pub const RF_ERR_TIMEOUT: i32 = -3;
pub const RF_ERR_CONNECT: i32 = -4;
pub const RF_ERR_TLS: i32 = -5;
pub const RF_ERR_HTTP: i32 = -6;
pub const RF_ERR_REDIRECT: i32 = -7;
pub const RF_ERR_DECOMPRESS: i32 = -8;
pub const RF_ERR_PANIC: i32 = -99;

pub const RF_HTTP_VERSION_AUTO: u8 = 0;
pub const RF_HTTP_VERSION_1_ONLY: u8 = 1;
pub const RF_HTTP_VERSION_2_PRIOR_KNOWLEDGE: u8 = 2;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct RfHyperHeader {
    pub name_ptr: *const u8,
    pub name_len: usize,
    pub value_ptr: *const u8,
    pub value_len: usize,
}

unsafe impl Send for RfHyperHeader {}
unsafe impl Sync for RfHyperHeader {}

#[repr(C)]
pub struct RfHyperClientConfig {
    pub struct_size: u32,
    pub http_version_mode: u8,
    pub auto_decompress: u8,
    pub follow_redirects: u8,
    pub max_redirects: u8,
    pub danger_accept_invalid_certs: u8,
    pub _reserved0: u8,
    pub _reserved1: u16,
    pub pool_max_idle_per_host: u32,
    pub pool_idle_timeout_ms: u64,
    pub connect_timeout_ms: u64,
    pub worker_threads: u32,
    pub _reserved2: u32,
    pub proxy_url_ptr: *const u8,
    pub proxy_url_len: usize,
    pub user_agent_ptr: *const u8,
    pub user_agent_len: usize,
}

#[repr(C)]
pub struct RfHyperRequest {
    pub method_ptr: *const u8,
    pub method_len: usize,
    pub url_ptr: *const u8,
    pub url_len: usize,
    pub headers_ptr: *const RfHyperHeader,
    pub headers_count: usize,
    pub body_ptr: *const u8,
    pub body_len: usize,
    pub stream_mode: u8,
    pub _reserved: [u8; 7],
    pub timeout_ms: u64,
}

#[repr(C)]
pub struct RfHyperResponseView {
    pub status_code: u16,
    pub http_version: u8,
    pub is_streaming: u8,
    pub _reserved: u32,
    pub body_ptr: *const u8,
    pub body_len: usize,
    pub headers_ptr: *const RfHyperHeader,
    pub headers_count: usize,
}

/// Send completion callback:
/// - `user_handle`: opaque C# generation-tagged handle
/// - `status_code`: HTTP status code (0 on transport error)
/// - `err_code`: `RF_OK` (0) on success, negative error code on failure
/// - `resp_ptr`: owned `*mut c_void` (`*mut RfHyperResponse`) on success, null on error
/// - `err_ptr` / `err_len`: UTF-8 error message slice (valid only during callback)
pub type RfSendCallback = extern "C" fn(
    user_handle: u64,
    status_code: u16,
    err_code: i32,
    resp_ptr: *mut c_void,
    err_ptr: *const u8,
    err_len: usize,
);

/// Streaming body read callback:
/// - `user_handle`: opaque C# generation-tagged handle
/// - `bytes_read`: number of bytes written into caller's destination buffer (`0` = EOF)
/// - `err_code`: `RF_OK` (0) on success/EOF, negative error code on failure
/// - `err_ptr` / `err_len`: UTF-8 error message slice (valid only during callback)
pub type RfBodyReadCallback = extern "C" fn(
    user_handle: u64,
    bytes_read: usize,
    err_code: i32,
    err_ptr: *const u8,
    err_len: usize,
);

pub fn write_err_buf(err_buf: *mut u8, err_cap: usize, msg: &str) {
    if err_buf.is_null() || err_cap == 0 {
        return;
    }
    let bytes = msg.as_bytes();
    let n = bytes.len().min(err_cap - 1);
    unsafe {
        std::ptr::copy_nonoverlapping(bytes.as_ptr(), err_buf, n);
        *err_buf.add(n) = 0;
    }
}
