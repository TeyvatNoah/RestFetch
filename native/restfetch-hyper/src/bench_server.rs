use std::convert::Infallible;
use std::io::Write;
use std::net::SocketAddr;
use std::sync::Arc;
use std::time::Duration;

use bytes::Bytes;
use flate2::write::GzEncoder;
use flate2::Compression;
use http::header::{AUTHORIZATION, CONTENT_ENCODING, CONTENT_TYPE, LOCATION, RETRY_AFTER};
use http::{Method, Request, Response, StatusCode};
use http_body_util::{BodyExt, Full};
use hyper::body::Incoming;
use hyper::service::service_fn;
use hyper_util::rt::{TokioExecutor, TokioIo};
use hyper_util::server::conn::auto::Builder as AutoServerBuilder;
use tokio::net::TcpListener;
use tokio::runtime::Runtime;
use tokio::sync::oneshot;

pub struct RfBenchServer {
    pub rt: Runtime,
    pub shutdown_tx: Option<oneshot::Sender<()>>,
    pub port: u16,
}

pub fn start_bench_server() -> Result<RfBenchServer, String> {
    let rt = tokio::runtime::Builder::new_multi_thread()
        .worker_threads(2)
        .enable_all()
        .thread_name("rf-bench-srv")
        .build()
        .map_err(|e| format!("failed to start bench server runtime: {e}"))?;

    let user_json: Arc<Bytes> = Arc::new(Bytes::from_static(
        br#"{"id":114514,"age":24,"name":"RestFetchBenchUser"}"#,
    ));

    let mut large_buf = String::with_capacity(64 * 1024);
    large_buf.push('[');
    for i in 0..500 {
        if i > 0 {
            large_buf.push(',');
        }
        large_buf.push_str(&format!(
            r#"{{"id":{i},"age":{},"name":"RestFetchBenchUser_{i:04}"}}"#,
            20 + (i % 40)
        ));
    }
    large_buf.push(']');
    let large_json: Arc<Bytes> = Arc::new(Bytes::from(large_buf));

    let mut gz = GzEncoder::new(Vec::new(), Compression::fast());
    let _ = gz.write_all(user_json.as_ref());
    let gzip_user_json: Arc<Bytes> = Arc::new(Bytes::from(gz.finish().unwrap_or_default()));

    let (shutdown_tx, mut shutdown_rx) = oneshot::channel::<()>();
    let (port_tx, port_rx) = std::sync::mpsc::channel::<u16>();

    rt.spawn(async move {
        let listener = TcpListener::bind(SocketAddr::from(([127, 0, 0, 1], 0)))
            .await
            .expect("bind loopback");
        let port = listener.local_addr().expect("local_addr").port();
        let _ = port_tx.send(port);

        let srv_builder = Arc::new(AutoServerBuilder::new(TokioExecutor::new()));

        loop {
            tokio::select! {
                _ = &mut shutdown_rx => break,
                accepted = listener.accept() => {
                    let Ok((stream, _)) = accepted else { break; };
                    let _ = stream.set_nodelay(true);
                    let io = TokioIo::new(stream);
                    let user_json = user_json.clone();
                    let large_json = large_json.clone();
                    let gzip_user_json = gzip_user_json.clone();
                    let srv_builder = srv_builder.clone();

                    tokio::spawn(async move {
                        let svc = service_fn(move |req: Request<Incoming>| {
                            let user_json = user_json.clone();
                            let large_json = large_json.clone();
                            let gzip_user_json = gzip_user_json.clone();
                            async move {
                                let path = req.uri().path().to_owned();
                                let method = req.method().clone();
                                let headers = req.headers().clone();

                                if path == "/slow" {
                                    tokio::time::sleep(Duration::from_secs(5)).await;
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::OK)
                                            .header(CONTENT_TYPE, "text/plain")
                                            .body(Full::new(Bytes::from_static(b"slow-done")))
                                            .unwrap(),
                                    );
                                }

                                if path == "/gzip" {
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::OK)
                                            .header(CONTENT_TYPE, "application/json")
                                            .header(CONTENT_ENCODING, "gzip")
                                            .body(Full::new((*gzip_user_json).clone()))
                                            .unwrap(),
                                    );
                                }

                                if path == "/redirect" {
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::FOUND)
                                            .header(LOCATION, "/users/114514")
                                            .body(Full::new(Bytes::new()))
                                            .unwrap(),
                                    );
                                }

                                if path == "/sse" {
                                    let sse = concat!(
                                        "id: 1\nevent: message\ndata: {\"id\":1,\"age\":20,\"name\":\"Alice\"}\n\n",
                                        "id: 2\nevent: message\ndata: {\"id\":2,\"age\":21,\"name\":\"Bob\"}\n\n",
                                        "id: 3\nevent: done\ndata: {\"id\":3,\"age\":22,\"name\":\"Carol\"}\n\n"
                                    );
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::OK)
                                            .header(CONTENT_TYPE, "text/event-stream; charset=utf-8")
                                            .body(Full::new(Bytes::from_static(sse.as_bytes())))
                                            .unwrap(),
                                    );
                                }

                                if path == "/echo-headers" {
                                    let auth = headers
                                        .get(AUTHORIZATION)
                                        .and_then(|v| v.to_str().ok())
                                        .unwrap_or("");
                                    let custom = headers
                                        .get("x-test-header")
                                        .and_then(|v| v.to_str().ok())
                                        .unwrap_or("");
                                    let body = format!("{{\"auth\":\"{auth}\",\"custom\":\"{custom}\"}}");
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::OK)
                                            .header(CONTENT_TYPE, "application/json")
                                            .header("x-response-tag", "hyper-ok")
                                            .body(Full::new(Bytes::from(body)))
                                            .unwrap(),
                                    );
                                }

                                if path == "/status/503" {
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::SERVICE_UNAVAILABLE)
                                            .header(CONTENT_TYPE, "text/plain")
                                            .header(RETRY_AFTER, "1")
                                            .body(Full::new(Bytes::from_static(b"service unavailable")))
                                            .unwrap(),
                                    );
                                }

                                if path == "/large" {
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::OK)
                                            .header(CONTENT_TYPE, "application/json")
                                            .body(Full::new((*large_json).clone()))
                                            .unwrap(),
                                    );
                                }

                                if method == Method::POST && path == "/users" {
                                    let body_bytes = match req.into_body().collect().await {
                                        Ok(c) => c.to_bytes(),
                                        Err(_) => Bytes::new(),
                                    };
                                    let resp_bytes = if body_bytes.is_empty() {
                                        (*user_json).clone()
                                    } else {
                                        body_bytes
                                    };
                                    return Ok::<_, Infallible>(
                                        Response::builder()
                                            .status(StatusCode::OK)
                                            .header(CONTENT_TYPE, "application/json")
                                            .body(Full::new(resp_bytes))
                                            .unwrap(),
                                    );
                                }

                                Ok::<_, Infallible>(
                                    Response::builder()
                                        .status(StatusCode::OK)
                                        .header(CONTENT_TYPE, "application/json")
                                        .header("x-server", "rf-hyper-bench")
                                        .body(Full::new((*user_json).clone()))
                                        .unwrap(),
                                )
                            }
                        });
                        let _ = srv_builder.serve_connection(io, svc).await;
                    });
                }
            }
        }
    });

    let port = port_rx
        .recv()
        .map_err(|e| format!("failed receiving bench server port: {e}"))?;

    Ok(RfBenchServer {
        rt,
        shutdown_tx: Some(shutdown_tx),
        port,
    })
}
