"""Exclusive write lock of one vault, shared by every process of this computer that writes notes to it.

It leaves no file behind: a named mutex on Windows, a lock on the vault folder itself elsewhere. The operating system
releases both when the holder dies. Processes that see the vault through different systems (Windows and WSL, a network
share from two computers) do not exclude each other.

Re-entrant in a thread, exclusive between threads, and one object per vault in a process, so two storage engines on the
same vault never wait for each other inside one thread.
"""
from __future__ import annotations

import contextlib
import hashlib
import os
import threading
import time
from typing import Any, ContextManager, Dict, Iterator

_POLL = 0.02


class _WindowsMutex:
    _WAIT_OBJECT_0, _WAIT_ABANDONED, _WAIT_TIMEOUT = 0x0, 0x80, 0x102

    def __init__(self, root: str):
        import ctypes
        from ctypes import wintypes

        self._error = lambda: ctypes.WinError(ctypes.get_last_error())
        k = self._k = ctypes.WinDLL("kernel32", use_last_error=True)
        k.CreateMutexW.argtypes, k.CreateMutexW.restype = [wintypes.LPVOID, wintypes.BOOL, wintypes.LPCWSTR], wintypes.HANDLE
        k.WaitForSingleObject.argtypes, k.WaitForSingleObject.restype = [wintypes.HANDLE, wintypes.DWORD], wintypes.DWORD
        k.ReleaseMutex.argtypes = k.CloseHandle.argtypes = [wintypes.HANDLE]
        # Global: a service and the owner's session must meet on the same mutex.
        self._name = "Global\\ai-memory-vault-notes-" + hashlib.sha256(root.encode("utf-8")).hexdigest()[:32]
        self._handle = None

    def acquire(self, timeout: float) -> bool:
        handle = self._k.CreateMutexW(None, False, self._name)
        if not handle:
            raise self._error()
        self._handle = handle
        try:
            result = self._k.WaitForSingleObject(handle, int(max(0.0, timeout) * 1000))
            # Abandoned: the last writer died. Each note is replaced in one step, so none is half written.
            if result in (self._WAIT_OBJECT_0, self._WAIT_ABANDONED):
                return True
            if result != self._WAIT_TIMEOUT:
                raise self._error()
        except BaseException:  # Ctrl+C can arrive after the wait has already succeeded
            self.release()
            raise
        self.release()
        return False

    def release(self) -> None:
        """Safe to call when nothing is held: Windows then only refuses the ReleaseMutex."""
        handle, self._handle = self._handle, None
        if handle:
            self._k.ReleaseMutex(handle)
            self._k.CloseHandle(handle)


class _FolderLock:
    def __init__(self, root: str):
        self._root = root
        self._fd = None

    def acquire(self, timeout: float) -> bool:
        import fcntl

        os.makedirs(self._root, exist_ok=True)
        fd = os.open(self._root, os.O_RDONLY)
        deadline = time.monotonic() + max(0.0, timeout)
        try:
            while True:
                try:
                    fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                    self._fd, fd = fd, None
                    return True
                except BlockingIOError:
                    if time.monotonic() >= deadline:
                        return False
                    time.sleep(_POLL)
        finally:
            if fd is not None:
                os.close(fd)

    def release(self) -> None:
        import fcntl

        fd, self._fd = self._fd, None
        if fd is not None:
            fcntl.flock(fd, fcntl.LOCK_UN)  # closing alone would leave the lock with a child forked meanwhile
            os.close(fd)


class VaultWriteLock:
    def __init__(self, root: str):
        self._processes = _WindowsMutex(root) if os.name == "nt" else _FolderLock(root)
        self._threads = threading.RLock()
        self._depth = 0

    @contextlib.contextmanager
    def hold(self, timeout: float) -> Iterator[None]:
        """Raises TimeoutError when other threads and processes together keep it longer than ``timeout``."""
        refusal = f"vault write lock not acquired within {timeout} s"
        deadline = time.monotonic() + timeout
        if not self._threads.acquire(timeout=max(0.0, timeout)):
            raise TimeoutError(refusal)
        outer = self._depth
        try:
            if outer == 0 and not self._processes.acquire(deadline - time.monotonic()):
                raise TimeoutError(refusal)
            self._depth = outer + 1
            yield
        finally:
            self._depth = outer
            try:
                if outer == 0:
                    self._processes.release()
            finally:
                self._threads.release()


_LOCKS: Dict[str, VaultWriteLock] = {}
_LOCKS_GUARD = threading.Lock()


def lock_for(vault_root: str) -> VaultWriteLock:
    root = os.path.normcase(os.path.realpath(vault_root))
    with _LOCKS_GUARD:
        if root not in _LOCKS:
            _LOCKS[root] = VaultWriteLock(root)
        return _LOCKS[root]


def write_lock_of(storage: Any, otherwise: Any = None) -> ContextManager[Any]:
    """The write lock of a storage, or ``otherwise`` (default: nothing) for one without it (in-memory, sqlite, stubs)."""
    lock = getattr(storage, "write_lock", None)
    if callable(lock):
        return lock()
    return otherwise if otherwise is not None else contextlib.nullcontext()
