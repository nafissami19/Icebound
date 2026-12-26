"""Draws the app icon (a snowflake on ice) and writes it as a multi-size .ico. Usage: make_icon.py out.ico"""
import math, struct, sys, zlib


def png(n):
    ss, rows = 3, bytearray()
    for y in range(n):
        rows.append(0)
        for x in range(n):
            acc = [0.0] * 4
            for j in range(ss):
                for i in range(ss):
                    u = ((x + (i + .5) / ss) / n) * 2 - 1
                    v = ((y + (j + .5) / ss) / n) * 2 - 1
                    qx, qy = abs(u) - .62, abs(v) - .62
                    d = math.hypot(max(qx, 0), max(qy, 0)) + min(max(qx, qy), 0) - .32
                    if d > 0:
                        continue
                    t = (v + 1) / 2
                    c = [70 - 40 * t, 160 - 60 * t, 205 - 50 * t]
                    if d > -.09:
                        c = [190, 230, 244]
                    r, a = math.hypot(u, v), math.atan2(v, u) + math.pi / 6
                    s = math.pi / 3
                    a = abs((a % s) - s / 2)
                    a = s / 2 - a
                    px, py = r * math.cos(a), r * math.sin(a)

                    def seg(ax, ay, bx, by):
                        k = max(0, min(1, ((px - ax) * (bx - ax) + (py - ay) * (by - ay)) / ((bx - ax) ** 2 + (by - ay) ** 2)))
                        return math.hypot(px - ax - k * (bx - ax), py - ay - k * (by - ay))
                    f = min(seg(0, 0, .66, 0), seg(.36, 0, .54, .18))
                    if f < (.085 if n <= 24 else .055):
                        c = [255, 255, 255]
                    for k in range(3):
                        acc[k] += c[k]
                    acc[3] += 1
            m = acc[3]
            rows += bytes([int(acc[k] / m) if m else 0 for k in range(3)] + [int(255 * m / ss / ss)])

    def chunk(t, d):
        return struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d))
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', n, n, 8, 6, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(bytes(rows), 9)) + chunk(b'IEND', b'')


sizes = [16, 24, 32, 48, 256]
images = [png(n) for n in sizes]
offset, head, body = 6 + 16 * len(sizes), struct.pack('<HHH', 0, 1, len(sizes)), b''
for n, im in zip(sizes, images):
    head += struct.pack('<BBBBHHII', n % 256, n % 256, 0, 0, 1, 32, len(im), offset + len(body))
    body += im
open(sys.argv[1], 'wb').write(head + body)
