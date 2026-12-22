using System.Collections.Concurrent;
using System.Text.Json;
using Cutout3D.Models;

namespace Cutout3D.Services;

public class CutoutSession
{
    public string SessionId { get; set; } = "";
    public byte[] ImageBytes { get; set; } = Array.Empty<byte>();
    public string ContentType { get; set; } = "image/png";
    public string FileName { get; set; } = "cutouts.png";
    public ImageLayoutInfo Layout { get; set; } = new();
    public List<CutoutShape> Cutouts { get; set; } = new();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public class SessionStore
{
    private readonly ConcurrentDictionary<string, CutoutSession> _sessions = new();
    private readonly string _calibrationPath;
    private readonly object _calLock = new();
    private CalibrationProfile _calibration;

    public SessionStore(IWebHostEnvironment env)
    {
        _calibrationPath = Path.Combine(env.ContentRootPath, "calibration.json");
        _calibration = LoadCalibration();
    }

    public CutoutSession Create(byte[] imageBytes, string contentType, string fileName, ImageLayoutInfo layout, List<CutoutShape> cutouts)
    {
        // Keep memory tidy if many uploads happen in one run
        if (_sessions.Count > 20)
        {
            var oldest = _sessions.OrderBy(kv => kv.Value.CreatedUtc).FirstOrDefault().Key;
            if (oldest != null) _sessions.TryRemove(oldest, out _);
        }

        var session = new CutoutSession
        {
            SessionId = Guid.NewGuid().ToString("N")[..12],
            ImageBytes = imageBytes,
            ContentType = contentType,
            FileName = fileName,
            Layout = layout,
            Cutouts = cutouts
        };
        _sessions[session.SessionId] = session;
        return session;
    }

    public bool TryGet(string sessionId, out CutoutSession session) =>
        _sessions.TryGetValue(sessionId, out session!);

    public void UpdateDetection(string sessionId, ImageLayoutInfo layout, List<CutoutShape> cutouts)
    {
        if (_sessions.TryGetValue(sessionId, out var session))
        {
            session.Layout = layout;
            session.Cutouts = cutouts;
        }
    }

    public CalibrationProfile GetCalibration()
    {
        lock (_calLock) return _calibration;
    }

    public CalibrationProfile SaveCalibration(CalibrationProfile profile)
    {
        lock (_calLock)
        {
            _calibration = profile;
            try
            {
                var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_calibrationPath, json);
            }
            catch
            {
                // Non-fatal if disk write fails
            }
            return _calibration;
        }
    }

    private CalibrationProfile LoadCalibration()
    {
        try
        {
            if (File.Exists(_calibrationPath))
            {
                var json = File.ReadAllText(_calibrationPath);
                var loaded = JsonSerializer.Deserialize<CalibrationProfile>(json);
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new CalibrationProfile();
    }
}
