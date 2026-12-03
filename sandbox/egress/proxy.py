"""Krevu's egress proxy: the only way out of a sandbox, and only during a named install step.

An HTTP CONNECT proxy (HTTPS only) that lets a sandbox reach the package registries in
KREVU_EGRESS_ALLOW and nothing else. It runs in its own container on two networks: Docker's
bridge (out) and an internal network with no route out (in). A sandbox joins the internal
network only for deps.install and leaves it right after (docs/sandbox.md).

Every request is logged as one line: ALLOW or DENY, host and port. Standard library only.
"""

from __future__ import annotations

import asyncio
import os
import sys

ALLOW = {h.strip().lower() for h in os.environ.get("KREVU_EGRESS_ALLOW", "").split(",") if h.strip()}
PORT = int(os.environ.get("KREVU_EGRESS_PORT", "3128"))
IDLE = 120          # seconds without traffic before a tunnel is closed


def log(*parts: object) -> None:
    print(*parts, file=sys.stdout, flush=True)


async def pipe(reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
    try:
        while True:
            data = await asyncio.wait_for(reader.read(65536), IDLE)
            if not data:
                break
            writer.write(data)
            await writer.drain()
    except (asyncio.TimeoutError, ConnectionError, OSError):
        pass
    finally:
        try:
            writer.close()
        except OSError:
            pass


async def handle(reader: asyncio.StreamReader, writer: asyncio.StreamWriter) -> None:
    try:
        head = await asyncio.wait_for(reader.readuntil(b"\r\n\r\n"), 15)
    except (asyncio.TimeoutError, asyncio.IncompleteReadError, asyncio.LimitOverrunError, ConnectionError):
        writer.close()
        return
    line = head.split(b"\r\n", 1)[0].decode("latin-1")
    parts = line.split()
    if len(parts) != 3 or parts[0].upper() != "CONNECT":
        log("DENY", "not-connect", line[:120])
        writer.write(b"HTTP/1.1 405 Only CONNECT\r\nContent-Length: 0\r\n\r\n")
        await writer.drain()
        writer.close()
        return
    host, _, port = parts[1].rpartition(":")
    host = host.strip("[]").lower()
    if host not in ALLOW or port != "443":
        log("DENY", f"{host}:{port}")
        writer.write(b"HTTP/1.1 403 Not an allowed registry\r\nContent-Length: 0\r\n\r\n")
        await writer.drain()
        writer.close()
        return
    try:
        up_reader, up_writer = await asyncio.wait_for(asyncio.open_connection(host, 443), 15)
    except (OSError, asyncio.TimeoutError) as e:
        log("FAIL", f"{host}:443", type(e).__name__)
        writer.write(b"HTTP/1.1 502 Upstream unreachable\r\nContent-Length: 0\r\n\r\n")
        await writer.drain()
        writer.close()
        return
    log("ALLOW", f"{host}:443")
    writer.write(b"HTTP/1.1 200 Connection established\r\n\r\n")
    await writer.drain()
    await asyncio.gather(pipe(reader, up_writer), pipe(up_reader, writer))


async def main() -> None:
    server = await asyncio.start_server(handle, "0.0.0.0", PORT)
    log("READY", PORT, "allow", ",".join(sorted(ALLOW)))
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    asyncio.run(main())
