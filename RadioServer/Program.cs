using System.Collections.Concurrent;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Раздаем статические файлы из папки wwwroot (сайт и музыку)
app.UseDefaultFiles();
app.UseStaticFiles();

// Наш менеджер станций
var manager = new StationManager();

// 1. Отдаем HTML страницу по корневому адресу
app.MapGet("/", () => Results.Redirect("/index.html"));

// 2. Эндпоинт для получения списка станций (JSON)
app.MapGet("/stations", () =>
{
    var stations = manager.GetStationsInfo();
    return Results.Json(stations);
});

// 3. Эндпоинт потоковой передачи аудио
app.MapGet("/stream/{station}", async (string station, HttpContext context) =>
{
    if (!manager.StationExists(station))
    {
        context.Response.StatusCode = 404;
        await context.Response.WriteAsync("Станция не найдена");
        return;
    }

    // Устанавливаем заголовки для аудиопотока
    context.Response.ContentType = "audio/mpeg";
    context.Response.Headers["Cache-Control"] = "no-cache";
    context.Response.Headers["X-Accel-Buffering"] = "no";
    context.Response.Headers["Transfer-Encoding"] = "chunked";

    // Регистрируем слушателя
    manager.AddListener(station);

    try
    {
        var buffer = new byte[8192];
        var cancellationToken = context.RequestAborted;

        while (!cancellationToken.IsCancellationRequested)
        {
            var (filePath, startPosition) = manager.GetCurrentTrackInfo(station);

            if (string.IsNullOrEmpty(filePath))
            {
                await Task.Delay(1000, cancellationToken);
                continue;
            }

            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (startPosition < fs.Length)
                    fs.Seek(startPosition, SeekOrigin.Begin);

                int bytesRead;
                while ((bytesRead = await fs.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    if (cancellationToken.IsCancellationRequested) break;

                    await context.Response.Body.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    await context.Response.Body.FlushAsync(cancellationToken);

                    manager.UpdatePosition(station, fs.Position);
                }
            }

            manager.NextTrack(station);
        }
    }
    catch (OperationCanceledException)
    {
        // Клиент закрыл вкладку
    }
    finally
    {
        manager.RemoveListener(station);
    }
});

app.Run();

// Класс для управления радиостанциями
public class StationManager
{
    private class Station
    {
        public List<string> Playlist { get; set; } = new();
        public int CurrentIndex { get; set; } = 0;
        public long CurrentPosition { get; set; } = 0;
        // ИСПРАВЛЕНИЕ: Делаем поле для счетчика
        public int ListenersCount = 0;
    }

    private readonly ConcurrentDictionary<string, Station> _stations = new();

    public StationManager()
    {
        string root = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "Music");

        LoadStation("rock", Path.Combine(root, "rock"));
        LoadStation("jazz", Path.Combine(root, "jazz"));
    }

    private void LoadStation(string id, string folderPath)
    {
        var station = new Station();
        if (Directory.Exists(folderPath))
        {
            var files = Directory.GetFiles(folderPath, "*.mp3");
            station.Playlist.AddRange(files);
        }
        _stations[id] = station;
    }

    public bool StationExists(string id) => _stations.ContainsKey(id);

    public void AddListener(string id)
    {
        if (_stations.TryGetValue(id, out var station))
        {
            Interlocked.Increment(ref station.ListenersCount); // Теперь работает!
        }
    }

    public void RemoveListener(string id)
    {
        if (_stations.TryGetValue(id, out var station))
        {
            Interlocked.Decrement(ref station.ListenersCount); // Теперь работает!
        }
    }

    public (string filePath, long position) GetCurrentTrackInfo(string id)
    {
        var station = _stations[id];
        if (station.Playlist.Count == 0) return ("", 0);

        return (station.Playlist[station.CurrentIndex], station.CurrentPosition);
    }

    public void UpdatePosition(string id, long position)
    {
        _stations[id].CurrentPosition = position;
    }

    public void NextTrack(string id)
    {
        var station = _stations[id];
        station.CurrentIndex = (station.CurrentIndex + 1) % station.Playlist.Count;
        station.CurrentPosition = 0;
    }

    public List<object> GetStationsInfo()
    {
        var result = new List<object>();
        foreach (var kvp in _stations)
        {
            string currentTrack = "Нет треков";
            if (kvp.Value.Playlist.Count > 0)
            {
                currentTrack = Path.GetFileName(kvp.Value.Playlist[kvp.Value.CurrentIndex]);
            }

            result.Add(new
            {
                id = kvp.Key,
                name = kvp.Key == "rock" ? "Рок" : "Джаз",
                listeners = kvp.Value.ListenersCount,
                currentTrack = currentTrack
            });
        }
        return result;
    }
}