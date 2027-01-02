//! A launch can finish while a previous library snapshot is still syncing.
//! Keep just the latest pending snapshot and retire when the queue is empty.
use super::Value;
use std::{
    io,
    sync::{Arc, Mutex},
    thread::{self, JoinHandle},
};

#[derive(Default)]
struct Pending {
    latest: Option<Value>,
    closed: bool,
}

pub(super) struct HistoryWrite {
    pending: Arc<Mutex<Pending>>,
    worker: JoinHandle<io::Result<()>>,
}

impl HistoryWrite {
    pub(super) fn start(
        mut snapshot: Value,
        mut save: impl FnMut(&Value) -> io::Result<()> + Send + 'static,
    ) -> io::Result<Self> {
        let pending = Arc::new(Mutex::new(Pending::default()));
        let queue = pending.clone();
        let worker = thread::Builder::new().name("launch-history".into()).spawn(move || loop {
            // File I/O and releasing the old library both happen outside the
            // lock. A later successful snapshot also covers earlier changes.
            let result = save(&snapshot);
            let next = {
                let mut state = queue.lock().unwrap();
                let Some(next) = state.latest.take() else {
                    // Close atomically with the empty check. Only now may
                    // the UI start another writer for the same file.
                    state.closed = true;
                    return result;
                };
                next
            };
            snapshot = next;
        })?;
        Ok(Self { pending, worker })
    }

    pub(super) fn offer(&self, snapshot: Value) -> Result<(), Value> {
        let obsolete = {
            let mut state = self.pending.lock().unwrap();
            if state.closed || self.is_finished() {
                return Err(snapshot);
            }
            state.latest.replace(snapshot)
        };
        drop(obsolete);
        Ok(())
    }

    pub(super) fn is_finished(&self) -> bool {
        self.worker.is_finished()
    }

    pub(super) fn finish(self) -> bool {
        matches!(self.worker.join(), Ok(Ok(())))
    }
}
