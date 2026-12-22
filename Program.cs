using System.IO.Compression;
using Cutout3D.Models;
using Cutout3D.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<CutoutDetector>();
builder.Services.AddSingleton<MeshGenerator>();
builder.Services.AddSingleton<PdfGenerator>();
builder.Services.AddSingleton<SessionStore>();

// Allow large high-res PNG uploads (up to 50 MB)
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 50 * 1024 * 1024);

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// 1. Upload image and detect cutouts
app.MapPost("/api/upload", async (HttpRequest req, CutoutDetector detector, SessionStore store) =>
{
    if (!req.HasFormContentType)
        return Results.BadRequest("Expected multipart/form-data.");

    var form = await req.ReadFormAsync();
    var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
    if (file == null || file.Length == 0)
        return Results.BadRequest("No image file uploaded.");

    using var ms = new MemoryStream();
    await file.CopyToAsync(ms);
    var bytes = ms.ToArray();

    var options = new DetectOptions();
    if (int.TryParse(form["whiteThreshold"], out var wt)) options.WhiteThreshold = wt;
    if (bool.TryParse(form["autoBridgeGap"], out var abg)) options.AutoBridgeGap = abg;
    if (double.TryParse(form["bridgeGapMm"], System.Globalization.CultureInfo.InvariantCulture, out var bg)) options.BridgeGapMm = bg;
    if (double.TryParse(form["pageMarginMm"], System.Globalization.CultureInfo.InvariantCulture, out var pm)) options.PageMarginMm = pm;
    if (int.TryParse(form["smoothIterations"], out var sm)) options.SmoothIterations = sm;
    if (bool.TryParse(form["defaultEyeletEnabled"], out var ey)) options.DefaultEyeletEnabled = ey;

    var (layout, cutouts) = detector.Detect(bytes, options);
    var session = store.Create(bytes, file.ContentType ?? "image/png", file.FileName, layout, cutouts);

    return Results.Ok(new DetectResult
    {
        SessionId = session.SessionId,
        Layout = layout,
        Cutouts = cutouts
    });
});

// 2. Re-detect cutouts on an existing session with updated parameters
app.MapPost("/api/redetect/{sessionId}", (string sessionId, DetectOptions options, CutoutDetector detector, SessionStore store) =>
{
    if (!store.TryGet(sessionId, out var session))
        return Results.NotFound("Session not found.");

    var (layout, cutouts) = detector.Detect(session.ImageBytes, options);
    store.UpdateDetection(sessionId, layout, cutouts);

    return Results.Ok(new DetectResult
    {
        SessionId = sessionId,
        Layout = layout,
        Cutouts = cutouts
    });
});

// 3. Serve original uploaded image for canvas preview
app.MapGet("/api/image/{sessionId}", (string sessionId, SessionStore store) =>
{
    if (!store.TryGet(sessionId, out var session))
        return Results.NotFound();
    return Results.File(session.ImageBytes, session.ContentType);
});

// 3b. Serve bundled example sheet so new users can test in one click
app.MapGet("/api/example", (IWebHostEnvironment env) =>
{
    var path = Path.Combine(env.ContentRootPath, "examples", "christmas_cutouts.png");
    if (!File.Exists(path))
        return Results.NotFound("Example image not found.");
    return Results.File(File.ReadAllBytes(path), "image/png", "christmas_cutouts.png");
});

// 4. Export Bambu-ready 3MF (multi-object, exact mm)
app.MapPost("/api/export/3mf", (Export3DRequest request, MeshGenerator generator, SessionStore store) =>
{
    if (!store.TryGet(request.SessionId, out var session))
        return Results.NotFound("Session not found.");

    var placed = generator.BuildPlateMeshes(session.Layout, session.Cutouts, request);
    if (placed.Count == 0)
        return Results.BadRequest("No enabled cutouts to export.");

    var bytes = ThreeMfWriter.Write3Mf(placed);
    var baseName = Path.GetFileNameWithoutExtension(session.FileName);
    return Results.File(bytes, "model/3mf", $"{baseName}_bambu.3mf");
});

// 5. Export individual STLs + combined plate STL as a ZIP
app.MapPost("/api/export/stls", (Export3DRequest request, MeshGenerator generator, SessionStore store) =>
{
    if (!store.TryGet(request.SessionId, out var session))
        return Results.NotFound("Session not found.");

    var placed = generator.BuildPlateMeshes(session.Layout, session.Cutouts, request);
    if (placed.Count == 0)
        return Results.BadRequest("No enabled cutouts to export.");

    using var ms = new MemoryStream();
    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (var pm in placed)
        {
            var safeName = string.Concat(pm.Mesh.Name.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' ? ch : '_'));
            var entry = zip.CreateEntry($"{safeName}.stl", CompressionLevel.Optimal);
            using var s = entry.Open();
            var stl = StlWriter.WriteBinaryStl(pm.Mesh);
            s.Write(stl, 0, stl.Length);
        }

        var combinedEntry = zip.CreateEntry("plate_combined.stl", CompressionLevel.Optimal);
        using var cs = combinedEntry.Open();
        var combinedStl = StlWriter.WriteCombinedStl(placed);
        cs.Write(combinedStl, 0, combinedStl.Length);
    }

    var baseName = Path.GetFileNameWithoutExtension(session.FileName);
    return Results.File(ms.ToArray(), "application/zip", $"{baseName}_stls.zip");
});

// 6. Export exact-scale calibrated A4 PDF
app.MapPost("/api/export/pdf", (ExportPdfRequest request, PdfGenerator pdfGen, SessionStore store) =>
{
    if (!store.TryGet(request.SessionId, out var session))
        return Results.NotFound("Session not found.");

    request.Calibration ??= store.GetCalibration();
    var pdfBytes = pdfGen.GenerateCutoutA4Pdf(session.ImageBytes, session.Layout, session.Cutouts, request);
    var baseName = Path.GetFileNameWithoutExtension(session.FileName);
    return Results.File(pdfBytes, "application/pdf", $"{baseName}_A4_exact.pdf");
});

// 7. Calibration profile get/save
app.MapGet("/api/calibration", (SessionStore store) => Results.Ok(store.GetCalibration()));

app.MapPost("/api/calibration", (CalibrationProfile profile, SessionStore store) =>
{
    var saved = store.SaveCalibration(profile);
    return Results.Ok(saved);
});

// 8. Calibration Kit Downloads (2D A4 PDF + 3D 3MF & STL)
app.MapGet("/api/calibration/pdf", (double? size, PdfGenerator pdfGen) =>
{
    double s = Math.Clamp(size ?? 150.0, 50.0, 180.0);
    var pdf = pdfGen.GenerateCalibrationPdf(s);
    return Results.File(pdf, "application/pdf", $"calibration_2d_A4_{s:0}mm.pdf");
});

app.MapGet("/api/calibration/3mf", (double? size, double? thickness, MeshGenerator generator) =>
{
    double s = Math.Clamp(size ?? 150.0, 50.0, 180.0);
    double t = Math.Clamp(thickness ?? 2.0, 0.8, 10.0);
    var mesh = generator.BuildCalibrationGauge(s, t);
    var bytes = ThreeMfWriter.WriteSingle3Mf(mesh, 40f, 40f);
    return Results.File(bytes, "model/3mf", $"calibration_3d_{s:0}mm.3mf");
});

app.MapGet("/api/calibration/stl", (double? size, double? thickness, MeshGenerator generator) =>
{
    double s = Math.Clamp(size ?? 150.0, 50.0, 180.0);
    double t = Math.Clamp(thickness ?? 2.0, 0.8, 10.0);
    var mesh = generator.BuildCalibrationGauge(s, t);
    var bytes = StlWriter.WriteBinaryStl(mesh);
    return Results.File(bytes, "application/octet-stream", $"calibration_3d_{s:0}mm.stl");
});

app.Run();
