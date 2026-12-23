//! The connection to the mod in the running game: one JSON object per line over a local socket.
//! The mod writes its port and a token to `link.json` when the game starts.

use serde::Deserialize;
use serde_json::{Value, json};
use std::io::{BufRead, BufReader, Write};
use std::net::{Ipv4Addr, SocketAddr, TcpStream};
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{Receiver, Sender, channel};
use std::time::Duration;

const RETRY: Duration = Duration::from_secs(1);
const CONNECT_TIMEOUT: Duration = Duration::from_millis(500);

#[derive(Deserialize)]
struct LinkFile {
    port: u16,
    token: String,
}

pub enum LinkEvent {
    Connected(TcpStream),
    Message(Value),
    Disconnected,
}

/// Looks for the game in the background and reconnects whenever it starts again.
pub struct Link {
    events: Receiver<LinkEvent>,
    stream: Option<TcpStream>,
    stop: Arc<AtomicBool>,
}

impl Link {
    /// `wake` is called whenever there is something to read.
    pub fn new(mod_folder: PathBuf, wake: impl Fn() + Send + 'static) -> Self {
        let (sender, events) = channel();
        let stop = Arc::new(AtomicBool::new(false));
        let stopped = stop.clone();
        std::thread::spawn(move || {
            while !stopped.load(Ordering::Relaxed) {
                if let Some(stream) = connect(&mod_folder) {
                    serve(stream, &sender, &wake);
                }
                std::thread::sleep(RETRY);
            }
        });
        Self { events, stream: None, stop }
    }

    pub fn connected(&self) -> bool {
        self.stream.is_some()
    }

    pub fn poll(&mut self) -> Option<LinkEvent> {
        let event = self.events.try_recv().ok()?;
        match &event {
            LinkEvent::Connected(stream) => self.stream = stream.try_clone().ok(),
            LinkEvent::Disconnected => self.stream = None,
            LinkEvent::Message(_) => {}
        }
        Some(event)
    }

    pub fn send(&mut self, message: &Value) {
        if let Some(stream) = &mut self.stream
            && stream.write_all(format!("{message}\n").as_bytes()).is_err()
        {
            self.stream = None;
        }
    }
}

impl Drop for Link {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        if let Some(stream) = &self.stream {
            let _ = stream.shutdown(std::net::Shutdown::Both);
        }
    }
}

fn connect(mod_folder: &Path) -> Option<TcpStream> {
    let text = std::fs::read_to_string(mod_folder.join("link.json")).ok()?;
    let file: LinkFile = serde_json::from_str(&text).ok()?;
    let address = SocketAddr::from((Ipv4Addr::LOCALHOST, file.port));
    let mut stream = TcpStream::connect_timeout(&address, CONNECT_TIMEOUT).ok()?;
    stream.set_nodelay(true).ok()?;
    // A game that stopped reading must not freeze the window.
    stream.set_write_timeout(Some(Duration::from_secs(1))).ok()?;
    stream.write_all(format!("{}\n", json!({ "token": file.token })).as_bytes()).ok()?;
    Some(stream)
}

fn serve(stream: TcpStream, sender: &Sender<LinkEvent>, wake: &impl Fn()) {
    let Ok(reader) = stream.try_clone() else {
        return;
    };
    let mut connected = false;
    for line in BufReader::new(reader).lines() {
        let Some(message) = line.ok().and_then(|line| serde_json::from_str(&line).ok()) else {
            break;
        };
        // An old link.json can point to a port of another program, so only a real answer counts.
        if !connected {
            let Ok(stream) = stream.try_clone() else {
                break;
            };
            if sender.send(LinkEvent::Connected(stream)).is_err() {
                return;
            }
            connected = true;
        }
        if sender.send(LinkEvent::Message(message)).is_err() {
            return;
        }
        wake();
    }
    if connected {
        let _ = sender.send(LinkEvent::Disconnected);
        wake();
    }
}
