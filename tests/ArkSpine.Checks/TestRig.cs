using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace ArkSpine.Checks;

/// <summary>Original geometric toy, entirely synthesized for the tests. No game files.</summary>
public static class TestRig
{
    public static readonly byte[] Atlas = Encoding.UTF8.GetBytes("""
        rig.png
        size: 128, 128
        format: RGBA8888
        filter: Linear, Linear
        repeat: none
        tile
          rotate: false
          xy: 0, 0
          size: 128, 128
          orig: 128, 128
          offset: 0, 0
          index: -1
        """);

    public static readonly byte[] Json = Encoding.UTF8.GetBytes("""
        {
          "skeleton":{"hash":"test","spine":"3.8.99","width":100,"height":100},
          "bones":[{"name":"root"},{"name":"toy","parent":"root","y":50}],
          "slots":[{"name":"face","bone":"toy","attachment":"tile"}],
          "skins":[{"name":"default","attachments":{"face":{"tile":{"width":100,"height":100}}}}],
          "animations":{
            "Idle":{"bones":{"toy":{"translate":[{"y":0},{"time":0.8,"y":3},{"time":1.6,"y":0}]}}},
            "Move":{"bones":{"toy":{"rotate":[{"angle":-5},{"time":0.18,"angle":5},{"time":0.36,"angle":-5}]}}},
            "Sit_Begin":{"bones":{"toy":{"translate":[{"y":0},{"time":0.18,"y":-15}],"scale":[{"y":1},{"time":0.18,"y":0.7}]}}},
            "Sit_Loop":{"bones":{"toy":{"translate":[{"y":-15},{"time":1,"y":-15}],"scale":[{"y":0.7},{"time":1,"y":0.7}]}}},
            "Sit_End":{"bones":{"toy":{"translate":[{"y":-15},{"time":0.18,"y":0}],"scale":[{"y":0.7},{"time":0.18,"y":1}]}}},
            "Sleep":{"bones":{"toy":{"rotate":[{"angle":-15},{"time":1,"angle":-18},{"time":2,"angle":-15}]}}},
            "Special":{"bones":{"toy":{"rotate":[{"angle":0},{"time":0.2,"angle":30},{"time":0.4,"angle":-30},{"time":0.6,"angle":0}]}}},
            "Interact":{"bones":{"toy":{"scale":[{"x":1,"y":1},{"time":0.12,"x":1.15,"y":0.8},{"time":0.35,"x":1,"y":1}]}}},
            "PickUp":{"bones":{"toy":{"rotate":[{"angle":10},{"time":0.5,"angle":-10},{"time":1,"angle":10}]}}}
          }
        }
        """);

    public static readonly byte[] Png = Texture();

    public static readonly byte[] LayeredAtlas = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Atlas) +
        "\n\n" + Encoding.UTF8.GetString(Atlas).Replace("rig.png", "sky.png").Replace("tile", "hills"));
    public static readonly byte[] LayeredJson = Encoding.UTF8.GetBytes("""
        {
          "skeleton":{"hash":"test","spine":"3.8.99"},
          "bones":[{"name":"root"},{"name":"Background_A","parent":"root"},
            {"name":"BG_Scene","parent":"Background_A"},{"name":"land","parent":"BG_Scene"},
            {"name":"toy","parent":"Background_A"}],
          "slots":[{"name":"hills","bone":"land","attachment":"hills"},
            {"name":"O_BG_hair","bone":"toy","attachment":"tile"}],
          "skins":[{"name":"default","attachments":{
            "hills":{"hills":{"width":100,"height":103}},
            "O_BG_hair":{"tile":{"width":60,"height":60}}}}],
          "animations":{
            "Idle":{"bones":{"toy":{"translate":[{"y":0},{"time":0.8,"y":3},{"time":1.6,"y":0}]}}},
            "Interact":{"bones":{"toy":{"rotate":[{"angle":0},{"time":0.5,"angle":15},{"time":1,"angle":0}]}}}
          }
        }
        """);

    public static byte[] Hills()
    {
        var rgba = new byte[128 * 128 * 4];
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            int i = (y * 128 + x) * 4;
            int color = y > 95 + 9 * Math.Sin(x / 18d) ? 0x306976 :
                        y > 74 - 11 * Math.Cos(x / 16d) ? 0x63a6af :
                        (x-102)*(x-102) + (y-24)*(y-24) < 132 ? 0xffdd8b : 0xc6e8ef;
            rgba[i] = (byte)(color >> 16);
            rgba[i+1] = (byte)(color >> 8);
            rgba[i+2] = (byte)color;
            rgba[i+3] = 255;
        }
        return Encode(128, 128, rgba);
    }

    public static readonly byte[] MaskedMesh = Encoding.UTF8.GetBytes("""
        {
          "skeleton":{"hash":"mesh","spine":"3.8.99","width":100,"height":100},
          "bones":[{"name":"root"},{"name":"pivot","parent":"root"}],
          "slots":[{"name":"mask","bone":"root","attachment":"clip"},
                   {"name":"face","bone":"root","attachment":"tile","dark":"083025"},
                   {"name":"mark","bone":"root","attachment":"tile","blend":"additive","color":"ffffffff"}],
          "skins":[{"name":"default","attachments":{
            "mask":{"clip":{"type":"clipping","end":"face","vertexCount":4,"vertices":[-32,0,-32,100,32,100,32,0]}},
            "face":{"tile":{"type":"mesh","width":100,"height":100,
              "uvs":[0,1,0,0,1,0,1,1],"triangles":[0,1,2,2,3,0],
              "vertices":[1,0,-50,0,1, 2,0,-50,100,0.2,1,-50,100,0.8, 1,1,50,100,1, 1,0,50,0,1],"hull":4}},
            "mark":{"tile":{"x":44,"y":50,"width":8,"height":8}}
          }}],
          "animations":{"Relax_Loop":{
            "bones":{"pivot":{"translate":[{"x":0},{"time":0.5,"x":14},{"time":1,"x":0}]}},
            "deform":{"default":{"face":{"tile":[{},{"time":0.5,"offset":3,"vertices":[-10]},{"time":1}]}}}
          }}
        }
        """);

    // Small independent 3.8 binary with a region and a translate timeline.
    public static byte[] Binary()
    {
        using var file = new MemoryStream();
        void Byte(int value) => file.WriteByte((byte)value);
        void Text(string value) { Byte(value.Length + 1); file.Write(Encoding.ASCII.GetBytes(value)); }
        void Float(float value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteSingleBigEndian(bytes, value);
            file.Write(bytes);
        }
        Text("test"); Text("3.8.99");
        Float(-50); Float(0); Float(100); Float(100); Byte(0);
        Byte(1); Text("tile");
        Byte(1); Text("root");
        Float(0); Float(0); Float(0); Float(1); Float(1); Float(0); Float(0); Float(0);
        Byte(0); Byte(0);
        Byte(1); Text("face"); Byte(0);
        for (int i = 0; i < 8; i++) Byte(255);
        Byte(1); Byte(0);
        Byte(0); Byte(0); Byte(0); // IK, transform and path constraints
        Byte(1); Byte(0); Byte(1); Byte(1); Byte(0); Byte(0); Byte(0);
        Float(0); Float(0); Float(50); Float(1); Float(1); Float(100); Float(100);
        for (int i = 0; i < 4; i++) Byte(255);
        Byte(0); Byte(0);
        Byte(1); Text("Idle");
        Byte(0); Byte(1); Byte(0); Byte(1); Byte(1); Byte(2);
        Float(0); Float(0); Float(0); Byte(0); Float(1); Float(0); Float(2);
        for (int i = 0; i < 6; i++) Byte(0);
        return file.ToArray();
    }

    public static byte[] SideTexture() => Texture(true);

    private static byte[] Texture(bool sideView = false)
    {
        var pixels = new byte[128 * 128 * 4];
        for (int y = 0; y < 128; y++)
        for (int x = 0; x < 128; x++)
        {
            var p = new Vector2(x + .5f, y + .5f);
            var color = Vector4.Zero;
            void RoundBox(int cx, int cy, int w, int h, int r, int rgb)
            {
                var uv = Vector2.Abs(p - new Vector2(cx, cy)) - new Vector2(w * .5f - r, h * .5f - r);
                float alpha = Math.Clamp(.5f + r - Vector2.Max(uv, Vector2.Zero).Length(), 0, 1);
                var ink = new Vector4(rgb >> 16, (rgb >> 8) & 255, rgb & 255, 255);
                color = Vector4.Lerp(color, ink, alpha);
            }
            RoundBox(64, 22, 6, 32, 3, 0x173450);
            RoundBox(64, 9, 16, 16, 8, 0xffa73d);
            RoundBox(45, 111, 21, 25, 9, 0x173450);
            RoundBox(83, 111, 21, 25, 9, 0x173450);
            RoundBox(64, 92, 63, 36, 15, 0x12857c);
            RoundBox(64, 59, 112, 74, 28, 0x193955);
            RoundBox(64, 58, 104, 68, 25, 0x5ee5ca);
            RoundBox(64, 61, 84, 48, 18, 0x142e47);
            if (sideView)
            {
                RoundBox(68, 57, 11, 18, 5, 0xf2ffff);
                RoundBox(92, 57, 9, 18, 4, 0xf2ffff);
                RoundBox(82, 70, 10, 5, 2, 0xffbc61);
                // A conspicuous red nose makes facing direction testable in the actual GPU output.
                if (x >= 106 && x <= 125 && Math.Abs(y - 61) <= (126 - x) * .67f)
                    color = new Vector4(253, 69, 42, 255);
            }
            else
            {
                RoundBox(43, 59, 10, 20, 5, 0xf2ffff);
                RoundBox(78, 59, 10, 20, 5, 0xf2ffff);
                RoundBox(60, 69, 11, 5, 2, 0xffbc61);
            }
            int index = (128 * y + x) * 4;
            pixels[index] = (byte)color.X;
            pixels[index + 1] = (byte)color.Y;
            pixels[index + 2] = (byte)color.Z;
            pixels[index + 3] = (byte)color.W;
        }
        return Encode(128, 128, pixels);
    }

    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void UInt(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            output.Write(bytes);
        }
        void Chunk(string name, byte[] data)
        {
            UInt((uint)data.Length);
            uint crc = uint.MaxValue;
            foreach (byte b in Encoding.ASCII.GetBytes(name).Concat(data))
            {
                output.WriteByte(b);
                crc ^= b;
                for (int j = 0; j < 8; j++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
            UInt(~crc);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; header[9] = 6;
        Chunk("IHDR", header);
        using var compressed = new MemoryStream();
        using (var deflate = new ZLibStream(compressed, CompressionLevel.Fastest, true))
        {
            for (int y = 0; y < height; y++)
            {
                deflate.WriteByte(0);
                deflate.Write(rgba, y * width * 4, width * 4);
            }
        }
        Chunk("IDAT", compressed.ToArray());
        Chunk("IEND", []);
        return output.ToArray();
    }
}
