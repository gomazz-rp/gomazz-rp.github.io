import ipaddress
import json
import socket
import struct
import sys
from datetime import datetime, timezone
from pathlib import Path


def query_count(host, port):
    ip = socket.gethostbyname(host)
    request = b"SAMP" + ipaddress.IPv4Address(ip).packed + struct.pack("<H", port) + b"i"
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as connection:
        connection.settimeout(3.5)
        connection.connect((ip, port))
        for _ in range(2):
            connection.send(request)
            try:
                reply = connection.recv(4096)
            except TimeoutError:
                continue
            if len(reply) >= 16 and reply.startswith(request):
                players, limit = struct.unpack_from("<HH", reply, 12)
                if players <= limit and limit > 0:
                    return players, limit
    raise OSError("The server did not return a valid player count")


def main():
    config = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig"))
    try:
        players, limit = query_count(config["Host"], config["Port"])
    except OSError as error:
        print(f"Server status unavailable: {error}", file=sys.stderr)
        players = limit = None
    checked_at = datetime.now(timezone.utc).isoformat(timespec="seconds")
    print(json.dumps({"players": players, "limit": limit, "checkedAt": checked_at}))


if __name__ == "__main__":
    main()
