using System.Buffers.Binary;

const int size = 256;
var pixels = new byte[size * size * 4];

void Put(int x, int y, byte r, byte g, byte b, byte a = 255)
{
    if (x < 0 || x >= size || y < 0 || y >= size) return;
    var offset = ((size - 1 - y) * size + x) * 4;
    pixels[offset] = b; pixels[offset + 1] = g; pixels[offset + 2] = r; pixels[offset + 3] = a;
}

bool RoundedRect(int x, int y, int width, int height, int radius, int px, int py)
{
    var centerX = Math.Clamp(px, x + radius, x + width - radius - 1);
    var centerY = Math.Clamp(py, y + radius, y + height - radius - 1);
    var dx = px - centerX;
    var dy = py - centerY;
    return dx * dx + dy * dy <= radius * radius;
}

for (var y = 0; y < size; y++)
for (var x = 0; x < size; x++)
{
    var border = RoundedRect(10, 10, 236, 236, 44, x, y);
    if (border) Put(x, y, 20, 33, 61);
    if (RoundedRect(58, 42, 140, 172, 22, x, y)) Put(x, y, 255, 107, 53);
}

// White document fold and three crisp text lines.
for (var y = 55; y < 92; y++)
for (var x = 160; x < 186; x++)
    if (x + y >= 241) Put(x, y, 255, 255, 255);
for (var line = 0; line < 3; line++)
for (var y = 113 + line * 25; y < 123 + line * 25; y++)
for (var x = 83; x < (line == 2 ? 151 : 171); x++) Put(x, y, 255, 255, 255);

var maskBytes = size * size / 8;
var imageBytes = 40 + pixels.Length + maskBytes;
var output = Path.Combine(Directory.GetCurrentDirectory(), "desktop", "Assets", "fgje-compress-pdf.ico");
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
using var file = File.Create(output);
using var writer = new BinaryWriter(file);
writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)0);
writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(imageBytes); writer.Write(22);
writer.Write(40); writer.Write(size); writer.Write(size * 2); writer.Write((ushort)1); writer.Write((ushort)32);
writer.Write(0); writer.Write(pixels.Length); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
writer.Write(pixels); writer.Write(new byte[maskBytes]);
