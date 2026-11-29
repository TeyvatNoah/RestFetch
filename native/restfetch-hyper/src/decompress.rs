use std::io::Read;

use bytes::Bytes;
use flate2::read::{DeflateDecoder, GzDecoder, ZlibDecoder};

/// Decompresses buffered response bytes according to `Content-Encoding` header values.
/// Supports `gzip`, `x-gzip`, `deflate` (RFC 1950 zlib with raw deflate fallback), and `br`.
/// Returns `Ok(None)` when no supported encoding needs decoding (caller keeps original `Bytes` zero-copy).
pub fn maybe_decompress(
    content_encoding: Option<&str>,
    body: &Bytes,
) -> Result<Option<Bytes>, String> {
    let Some(raw_enc) = content_encoding else {
        return Ok(None);
    };
    if body.is_empty() {
        return Ok(None);
    }

    // Content-Encoding lists codings in application order; decode in reverse order.
    let encodings: Vec<&str> = raw_enc
        .split(',')
        .map(|s| s.trim())
        .filter(|s| !s.is_empty() && !s.eq_ignore_ascii_case("identity"))
        .collect();

    if encodings.is_empty() {
        return Ok(None);
    }

    // Only decode if every listed coding is supported.
    for enc in &encodings {
        if !matches!(
            enc.to_ascii_lowercase().as_str(),
            "gzip" | "x-gzip" | "deflate" | "br"
        ) {
            return Ok(None);
        }
    }

    let mut current: Vec<u8> = Vec::new();
    let mut is_first = true;

    for enc in encodings.iter().rev() {
        let input: &[u8] = if is_first { body.as_ref() } else { current.as_slice() };
        let decoded = match enc.to_ascii_lowercase().as_str() {
            "gzip" | "x-gzip" => {
                let mut decoder = GzDecoder::new(input);
                let mut out = Vec::with_capacity(input.len().saturating_mul(2));
                decoder
                    .read_to_end(&mut out)
                    .map_err(|e| format!("gzip decompression failed: {e}"))?;
                out
            }
            "deflate" => {
                let mut z = ZlibDecoder::new(input);
                let mut out = Vec::with_capacity(input.len().saturating_mul(2));
                if z.read_to_end(&mut out).is_ok() {
                    out
                } else {
                    out.clear();
                    let mut raw = DeflateDecoder::new(input);
                    raw.read_to_end(&mut out)
                        .map_err(|e| format!("deflate decompression failed: {e}"))?;
                    out
                }
            }
            "br" => {
                let mut decoder = brotli_decompressor::Decompressor::new(input, 4096);
                let mut out = Vec::with_capacity(input.len().saturating_mul(2));
                decoder
                    .read_to_end(&mut out)
                    .map_err(|e| format!("brotli decompression failed: {e}"))?;
                out
            }
            _ => unreachable!(),
        };
        current = decoded;
        is_first = false;
    }

    Ok(Some(Bytes::from(current)))
}
