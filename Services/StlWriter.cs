using System.Text;

namespace Cutout3D.Services;

public static class StlWriter
{
    public static byte[] WriteBinaryStl(Mesh3D mesh)
    {
        using var ms = new MemoryStream(84 + mesh.Triangles.Count * 50);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        // 80-byte header
        var header = new byte[80];
        var title = Encoding.ASCII.GetBytes($"Cutout3D - {mesh.Name} (mm)");
        Array.Copy(title, header, Math.Min(title.Length, 80));
        bw.Write(header);

        bw.Write((uint)mesh.Triangles.Count);

        foreach (var tri in mesh.Triangles)
        {
            var a = mesh.Vertices[tri.A];
            var b = mesh.Vertices[tri.B];
            var c = mesh.Vertices[tri.C];

            // Compute face normal
            float ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z;
            float vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
            float nx = uy * vz - uz * vy;
            float ny = uz * vx - ux * vz;
            float nz = ux * vy - uy * vx;
            float len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len > 1e-8f) { nx /= len; ny /= len; nz /= len; }

            bw.Write(nx); bw.Write(ny); bw.Write(nz);
            bw.Write(a.X); bw.Write(a.Y); bw.Write(a.Z);
            bw.Write(b.X); bw.Write(b.Y); bw.Write(b.Z);
            bw.Write(c.X); bw.Write(c.Y); bw.Write(c.Z);
            bw.Write((ushort)0); // attribute byte count
        }

        bw.Flush();
        return ms.ToArray();
    }

    public static byte[] WriteCombinedStl(List<PlacedMesh> placed, string name = "CutoutPlate")
    {
        var combined = new Mesh3D { Name = name };
        foreach (var p in placed)
            combined.Append(p.Mesh, p.OffsetX, p.OffsetY, 0);
        return WriteBinaryStl(combined);
    }
}
