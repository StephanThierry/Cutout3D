using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Cutout3D.Services;

/// <summary>
/// Writes standard 3MF archives (unit="millimeter") compatible with Bambu Studio, PrusaSlicer, OrcaSlicer, etc.
/// Each cutout is exported as an individual named object on the build plate.
/// </summary>
public static class ThreeMfWriter
{
    public static byte[] Write3Mf(List<PlacedMesh> placedMeshes)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "[Content_Types].xml",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" />
                  <Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml" />
                </Types>
                """);

            WriteEntry(zip, "_rels/.rels",
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Target="/3D/3dmodel.model" Id="rel0" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel" />
                </Relationships>
                """);

            var modelEntry = zip.CreateEntry("3D/3dmodel.model", CompressionLevel.Optimal);
            using var stream = modelEntry.Open();
            WriteModelXml(stream, placedMeshes);
        }

        return ms.ToArray();
    }

    public static byte[] WriteSingle3Mf(Mesh3D mesh, float offsetX = 50f, float offsetY = 50f)
    {
        return Write3Mf(new List<PlacedMesh>
        {
            new() { Mesh = mesh, OffsetX = offsetX, OffsetY = offsetY }
        });
    }

    private static void WriteEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        sw.Write(content);
    }

    private static void WriteModelXml(Stream stream, List<PlacedMesh> placedMeshes)
    {
        var inv = CultureInfo.InvariantCulture;
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true
        };

        using var xw = XmlWriter.Create(stream, settings);
        xw.WriteStartDocument();
        xw.WriteStartElement("model", "http://schemas.microsoft.com/3dmanufacturing/core/2015/02");
        xw.WriteAttributeString("unit", "millimeter");
        xw.WriteAttributeString("xml", "lang", null, "en-US");

        xw.WriteStartElement("metadata");
        xw.WriteAttributeString("name", "Application");
        xw.WriteString("Cutout3D");
        xw.WriteEndElement();

        xw.WriteStartElement("resources");
        for (int i = 0; i < placedMeshes.Count; i++)
        {
            var mesh = placedMeshes[i].Mesh;
            int id = i + 1;

            xw.WriteStartElement("object");
            xw.WriteAttributeString("id", id.ToString(inv));
            xw.WriteAttributeString("type", "model");
            xw.WriteAttributeString("name", mesh.Name);

            xw.WriteStartElement("mesh");

            xw.WriteStartElement("vertices");
            foreach (var v in mesh.Vertices)
            {
                xw.WriteStartElement("vertex");
                xw.WriteAttributeString("x", v.X.ToString("0.####", inv));
                xw.WriteAttributeString("y", v.Y.ToString("0.####", inv));
                xw.WriteAttributeString("z", v.Z.ToString("0.####", inv));
                xw.WriteEndElement();
            }
            xw.WriteEndElement(); // vertices

            xw.WriteStartElement("triangles");
            foreach (var t in mesh.Triangles)
            {
                xw.WriteStartElement("triangle");
                xw.WriteAttributeString("v1", t.A.ToString(inv));
                xw.WriteAttributeString("v2", t.B.ToString(inv));
                xw.WriteAttributeString("v3", t.C.ToString(inv));
                xw.WriteEndElement();
            }
            xw.WriteEndElement(); // triangles

            xw.WriteEndElement(); // mesh
            xw.WriteEndElement(); // object
        }
        xw.WriteEndElement(); // resources

        xw.WriteStartElement("build");
        for (int i = 0; i < placedMeshes.Count; i++)
        {
            var pm = placedMeshes[i];
            int id = i + 1;

            xw.WriteStartElement("item");
            xw.WriteAttributeString("objectid", id.ToString(inv));
            // 3MF affine transform: m00 m01 m02 m10 m11 m12 m20 m21 m22 m30 m31 m32
            string transform = $"1 0 0 0 1 0 0 0 1 {pm.OffsetX.ToString("0.####", inv)} {pm.OffsetY.ToString("0.####", inv)} 0";
            xw.WriteAttributeString("transform", transform);
            xw.WriteEndElement();
        }
        xw.WriteEndElement(); // build

        xw.WriteEndElement(); // model
        xw.WriteEndDocument();
    }
}
