using System.Diagnostics;

namespace TerrainGen;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("""
                TerrainGen generate <worldDir> [seed]   build terrain chunks + textures into GameData/Worlds/<world>
                TerrainGen decode <terrainDir> <out.png> heightmap preview + stats of existing chunks
                TerrainGen roundtrip <terrainDir> <tmpDir> decode, re-encode, decode again and compare
                TerrainGen sand <textureDir> [seed]     write the tileable sand detail texture set
                """);
            return 1;
        }
        var sw = Stopwatch.StartNew();
        switch (args[0])
        {
            case "decode":
            {
                var stats = new Voxel.DecodeStats();
                var h = Voxel.Decode(args[1], stats);
                PrintStats(h, stats);
                Png.Write(args[2], Preview(h));
                break;
            }
            case "roundtrip":
            {
                var s1 = new Voxel.DecodeStats();
                var h1 = Voxel.Decode(args[1], s1);
                PrintStats(h1, s1);
                Voxel.Encode(h1, null, args[2]);
                var s2 = new Voxel.DecodeStats();
                var h2 = Voxel.Decode(args[2], s2);
                PrintStats(h2, s2);
                double maxErr = 0, sum = 0; long n = 0;
                for (int x = 0; x < Voxel.WorldSize; x++)
                    for (int z = 0; z < Voxel.WorldSize; z++)
                    {
                        if (float.IsNaN(h1[x, z])) continue;
                        double e = Math.Abs(h1[x, z] - h2[x, z]);
                        maxErr = Math.Max(maxErr, e); sum += e; n++;
                    }
                Console.WriteLine($"height error: max {maxErr:F3} m, mean {sum / n:F4} m");
                break;
            }
            case "sand":
                SandTextures.Write(args[1], args.Length > 2 ? int.Parse(args[2]) : 1337);
                break;
            case "generate":
                Generator.Run(args[1], args.Length > 2 ? int.Parse(args[2]) : 1337);
                break;
            default:
                Console.WriteLine("unknown command " + args[0]);
                return 1;
        }
        Console.WriteLine($"done in {sw.Elapsed.TotalSeconds:F1}s");
        return 0;
    }

    static void PrintStats(float[,] h, Voxel.DecodeStats s)
    {
        float min = float.MaxValue, max = float.MinValue; double sum = 0; long n = 0, missing = 0;
        foreach (float v in h)
        {
            if (float.IsNaN(v)) { missing++; continue; }
            min = Math.Min(min, v); max = Math.Max(max, v); sum += v; n++;
        }
        Console.WriteLine($"height min {min:F2} max {max:F2} mean {sum / n:F2}, columns without ground {missing}");
        Console.WriteLine($"leaves {s.Leaves:N0}, inner {s.Inner:N0}, unmodified {s.Unmodified:N0}, raw {s.RawBytes / 1e6:F1} MB, gz {s.CompressedBytes / 1e6:F1} MB");
        for (int t = 0; t < 256; t++)
            if (s.LeafTypes[t] > 0) Console.WriteLine($"  leaf type {t}: {s.LeafTypes[t]:N0}");
    }

    /// 1024 px grayscale preview, north (+z) at the top.
    public static Image Preview(float[,] h)
    {
        const int size = 1024;
        int step = Voxel.WorldSize / size;
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in h) if (!float.IsNaN(v)) { min = Math.Min(min, v); max = Math.Max(max, v); }
        var img = new Image(size, size, 1);
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                float v = h[px * step, (size - 1 - py) * step];
                img[px, py, 0] = float.IsNaN(v) ? 0 : (v - min) / (max - min);
            }
        return img;
    }
}
