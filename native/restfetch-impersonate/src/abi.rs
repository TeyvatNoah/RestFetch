use std::ffi::c_void;

pub const RF_IMP_ABI_VERSION: u32 = 1;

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
pub struct RfImpHeader {
    pub name_ptr: *const u8,
    pub name_len: usize,
    pub value_ptr: *const u8,
    pub value_len: usize,
}

unsafe impl Send for RfImpHeader {}
unsafe impl Sync for RfImpHeader {}

#[repr(C)]
pub struct RfImpClientConfig {
    pub struct_size: u32,
    pub http_version_mode: u8,
    pub auto_decompress: u8,
    pub follow_redirects: u8,
    pub max_redirects: u8,
    pub danger_accept_invalid_certs: u8,
    pub enable_cookie_store: u8,
    pub emulate_http2: u8,
    pub emulate_headers: u8,
    pub pool_max_idle_per_host: u32,
    pub pool_idle_timeout_ms: u64,
    pub connect_timeout_ms: u64,
    pub worker_threads: u32,
    pub _reserved: u32,
    pub profile_ptr: *const u8,
    pub profile_len: usize,
    pub platform_ptr: *const u8,
    pub platform_len: usize,
    pub proxy_url_ptr: *const u8,
    pub proxy_url_len: usize,
    pub user_agent_ptr: *const u8,
    pub user_agent_len: usize,
}

#[repr(C)]
pub struct RfImpRequest {
    pub method_ptr: *const u8,
    pub method_len: usize,
    pub url_ptr: *const u8,
    pub url_len: usize,
    pub headers_ptr: *const RfImpHeader,
    pub headers_count: usize,
    pub body_ptr: *const u8,
    pub body_len: usize,
    pub stream_mode: u8,
    pub _reserved: [u8; 7],
    pub timeout_ms: u64,
}

#[repr(C)]
pub struct RfImpResponseView {
    pub status_code: u16,
    pub http_version: u8,
    pub is_streaming: u8,
    pub _reserved: u32,
    pub body_ptr: *const u8,
    pub body_len: usize,
    pub headers_ptr: *const RfImpHeader,
    pub headers_count: usize,
}

pub type RfSendCallback = extern "C" fn(
    user_handle: u64,
    status_code: u16,
    err_code: i32,
    resp_ptr: *mut c_void,
    err_ptr: *const u8,
    err_len: usize,
);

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
