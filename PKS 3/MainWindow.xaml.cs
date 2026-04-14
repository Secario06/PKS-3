using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace PKS_3;

public partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly MainViewModel _viewModel = new();
    private readonly ObservableCollection<RequestLogEntry> _allLogs = [];
    private readonly ConcurrentBag<MessageRecord> _messages = [];
    private readonly HttpClient _httpClient = new();
    private readonly string _logFilePath = Path.Combine(AppContext.BaseDirectory, "logs.txt");
    private readonly DispatcherTimer _refreshTimer;

    private HttpListener? _listener;
    private CancellationTokenSource? _serverCts;
    private DateTime? _serverStartedAt;
    private long _getCount;
    private long _postCount;
    private long _totalDurationMs;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.LogFilePath = $"Log file: {_logFilePath}";

        _refreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _refreshTimer.Tick += (_, _) => RefreshDashboard();
        _refreshTimer.Start();

        RefreshDashboard();
    }

    private async void StartServer_Click(object sender, RoutedEventArgs e)
    {
        if (_listener is not null)
        {
            _viewModel.ServerState = "Server running";
            return;
        }

        if (!int.TryParse(_viewModel.ServerPort, out var port) || port is < 1 or > 65535)
        {
            MessageBox.Show("Введите корректный порт от 1 до 65535.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _serverCts = new CancellationTokenSource();
        _viewModel.ServerUrl = $"http://localhost:{port}/";

        try
        {
            _listener.Start();
            _serverStartedAt = DateTime.Now;
            _viewModel.ServerRunning = true;
            _viewModel.ServerState = "Server running";
            AppendSystemLog($"Сервер запущен на http://localhost:{port}/");
            _ = Task.Run(() => AcceptLoopAsync(_serverCts.Token));
        }
        catch (HttpListenerException ex)
        {
            _listener.Close();
            _listener = null;
            _serverCts.Dispose();
            _serverCts = null;
            MessageBox.Show($"Не удалось запустить сервер: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void StopServer_Click(object sender, RoutedEventArgs e)
    {
        StopServer();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener;
        if (listener is null)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested || _listener is null || !_listener.IsListening)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => ProcessRequestAsync(context, cancellationToken), cancellationToken);
        }
    }

    private async Task ProcessRequestAsync(HttpListenerContext context, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var request = context.Request;
        var body = string.Empty;
        var statusCode = 200;
        string responseText;

        try
        {
            using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
            body = await reader.ReadToEndAsync(cancellationToken);

            if (request.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _getCount);
                var uptime = _serverStartedAt.HasValue ? DateTime.Now - _serverStartedAt.Value : TimeSpan.Zero;
                responseText = JsonSerializer.Serialize(new
                {
                    status = "running",
                    uptime = uptime.ToString(@"dd\.hh\:mm\:ss"),
                    totalRequests = _getCount + _postCount,
                    getRequests = _getCount,
                    postRequests = _postCount,
                    messagesStored = _messages.Count,
                    averageProcessingMs = GetAverageDuration()
                }, JsonOptions);
            }
            else if (request.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Increment(ref _postCount);
                var payload = JsonSerializer.Deserialize<ClientMessagePayload>(body, JsonOptions);
                if (payload is null || string.IsNullOrWhiteSpace(payload.Message))
                {
                    statusCode = 400;
                    responseText = JsonSerializer.Serialize(new { error = "Поле message обязательно." }, JsonOptions);
                }
                else
                {
                    var message = new MessageRecord
                    {
                        Id = Guid.NewGuid(),
                        Message = payload.Message,
                        CreatedAt = DateTime.Now
                    };
                    _messages.Add(message);
                    responseText = JsonSerializer.Serialize(new
                    {
                        id = message.Id,
                        savedAt = message.CreatedAt,
                        totalMessages = _messages.Count
                    }, JsonOptions);
                }
            }
            else
            {
                statusCode = 405;
                responseText = JsonSerializer.Serialize(new { error = "Поддерживаются только GET и POST." }, JsonOptions);
            }
        }
        catch (JsonException ex)
        {
            statusCode = 400;
            responseText = JsonSerializer.Serialize(new { error = $"Некорректный JSON: {ex.Message}" }, JsonOptions);
        }
        catch (Exception ex)
        {
            statusCode = 500;
            responseText = JsonSerializer.Serialize(new { error = ex.Message }, JsonOptions);
        }

        stopwatch.Stop();
        Interlocked.Add(ref _totalDurationMs, stopwatch.ElapsedMilliseconds);

        await WriteResponseAsync(context.Response, responseText, statusCode, cancellationToken);
        await AddLogEntryAsync("IN", request.HttpMethod, request.RawUrl ?? "/", FormatHeaders(request.Headers), body, statusCode, stopwatch.ElapsedMilliseconds);
        await Dispatcher.InvokeAsync(RefreshDashboard);
    }

    private async Task WriteResponseAsync(HttpListenerResponse response, string payload, int statusCode, CancellationToken cancellationToken)
    {
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";

        var buffer = Encoding.UTF8.GetBytes(payload);
        response.ContentLength64 = buffer.LongLength;
        await response.OutputStream.WriteAsync(buffer, cancellationToken);
        response.Close();
    }

    private async void SendRequest_Click(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(_viewModel.ClientUrl, UriKind.Absolute, out var uri))
        {
            MessageBox.Show("Введите корректный URL.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _viewModel.RequestTarget = IsLocalServerRequest(uri) ? "Your server" : "External API";
        using var request = new HttpRequestMessage(new HttpMethod(_viewModel.SelectedMethod), uri);
        if (_viewModel.SelectedMethod == "POST")
        {
            request.Content = new StringContent(_viewModel.RequestBody, Encoding.UTF8, "application/json");
        }

        var body = _viewModel.SelectedMethod == "POST" ? _viewModel.RequestBody : string.Empty;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var response = await _httpClient.SendAsync(request);
            var responseText = await response.Content.ReadAsStringAsync();
            stopwatch.Stop();

            _viewModel.ResponseText =
                $"Status: {(int)response.StatusCode} {response.ReasonPhrase}{Environment.NewLine}" +
                $"Headers:{Environment.NewLine}{response.Headers}{response.Content.Headers}{Environment.NewLine}" +
                responseText;

            await AddLogEntryAsync("OUT", _viewModel.SelectedMethod, uri.ToString(), FormatHeaders(request.Headers), body, (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _viewModel.ResponseText = $"Ошибка отправки запроса: {ex.Message}";
            await AddLogEntryAsync("OUT", _viewModel.SelectedMethod, uri.ToString(), FormatHeaders(request.Headers), body, 500, stopwatch.ElapsedMilliseconds);
        }

        RefreshDashboard();
    }

    private async Task AddLogEntryAsync(string direction, string method, string url, string headers, string body, int statusCode, long durationMs)
    {
        var entry = new RequestLogEntry
        {
            Timestamp = DateTime.Now,
            Direction = direction,
            Method = method,
            Url = url,
            Headers = headers,
            Body = string.IsNullOrWhiteSpace(body) ? "-" : body,
            StatusCode = statusCode,
            DurationMs = durationMs
        };

        await Dispatcher.InvokeAsync(() =>
        {
            _allLogs.Insert(0, entry);
            _viewModel.LogText = entry.Summary + Environment.NewLine + _viewModel.LogText;
            ApplyLogFilter();
        });

        await File.AppendAllTextAsync(_logFilePath, entry.Summary + Environment.NewLine, Encoding.UTF8);
    }

    private void ApplyLogFilter()
    {
        var filtered = _allLogs.Where(log => MatchesMethod(log) && MatchesStatus(log) && MatchesOnlyErrors(log)).ToList();
        _viewModel.FilteredLogs.Clear();
        foreach (var entry in filtered)
        {
            _viewModel.FilteredLogs.Add(entry);
        }

        _viewModel.DisplayedLogCount = filtered.Count;
    }

    private bool MatchesMethod(RequestLogEntry log)
    {
        return _viewModel.SelectedLogMethod == "All" || log.Method.Equals(_viewModel.SelectedLogMethod, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesStatus(RequestLogEntry log)
    {
        return _viewModel.SelectedLogStatus switch
        {
            "2xx" => log.StatusCode is >= 200 and < 300,
            "4xx" => log.StatusCode is >= 400 and < 500,
            "5xx" => log.StatusCode >= 500,
            _ => true
        };
    }

    private bool MatchesOnlyErrors(RequestLogEntry log)
    {
        return !_viewModel.OnlyErrors || log.StatusCode >= 400;
    }

    private void RefreshDashboard()
    {
        var uptime = _serverStartedAt.HasValue ? DateTime.Now - _serverStartedAt.Value : TimeSpan.Zero;
        var totalRequests = _getCount + _postCount;
        _viewModel.TotalRequestsText = totalRequests.ToString();
        _viewModel.AverageProcessingText = $"{GetAverageDuration():F0} ms";
        _viewModel.GetRequestsText = _getCount.ToString();
        _viewModel.PostRequestsText = _postCount.ToString();
        _viewModel.UptimeText = _serverStartedAt.HasValue ? $"Uptime: {uptime:dd\\.hh\\:mm\\:ss}" : "Uptime: not started";
        if (!_viewModel.ServerRunning)
        {
            _viewModel.ServerState = "Server stopped";
        }

        _viewModel.Statistics.Clear();
        _viewModel.Statistics.Add(new StatsItem { Metric = "GET-запросов", Value = _getCount.ToString() });
        _viewModel.Statistics.Add(new StatsItem { Metric = "POST-запросов", Value = _postCount.ToString() });
        _viewModel.Statistics.Add(new StatsItem { Metric = "Всего запросов", Value = totalRequests.ToString() });
        _viewModel.Statistics.Add(new StatsItem { Metric = "Сообщений сохранено", Value = _messages.Count.ToString() });
        _viewModel.Statistics.Add(new StatsItem { Metric = "Среднее время обработки, мс", Value = GetAverageDuration().ToString("F2") });
        _viewModel.Statistics.Add(new StatsItem { Metric = "Время работы сервера", Value = _serverStartedAt.HasValue ? uptime.ToString(@"dd\.hh\:mm\:ss") : "-" });

        UpdateChart();
    }

    private void UpdateChart()
    {
        var groups = _allLogs
            .Where(log => log.Direction == "IN")
            .GroupBy(log => _viewModel.SelectedChartGranularity == "Hour"
                ? new DateTime(log.Timestamp.Year, log.Timestamp.Month, log.Timestamp.Day, log.Timestamp.Hour, 0, 0)
                : new DateTime(log.Timestamp.Year, log.Timestamp.Month, log.Timestamp.Day, log.Timestamp.Hour, log.Timestamp.Minute, 0))
            .OrderBy(group => group.Key)
            .TakeLast(10)
            .ToList();

        var maxCount = Math.Max(1, groups.Select(group => group.Count()).DefaultIfEmpty(1).Max());

        _viewModel.ChartPoints.Clear();
        foreach (var group in groups)
        {
            var count = group.Count();
            _viewModel.ChartPoints.Add(new ChartPoint
            {
                Label = _viewModel.SelectedChartGranularity == "Hour" ? group.Key.ToString("HH:00") : group.Key.ToString("HH:mm"),
                Count = count,
                Height = 20 + 130.0 * count / maxCount
            });
        }
    }

    private double GetAverageDuration()
    {
        var totalRequests = _getCount + _postCount;
        return totalRequests == 0 ? 0 : (double)_totalDurationMs / totalRequests;
    }

    private static string FormatHeaders(System.Collections.Specialized.NameValueCollection headers)
    {
        return string.Join("; ", headers.AllKeys.Select(key => $"{key}={headers[key]}"));
    }

    private static string FormatHeaders(System.Net.Http.Headers.HttpHeaders headers)
    {
        return string.Join("; ", headers.Select(header => $"{header.Key}={string.Join(",", header.Value)}"));
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        ApplyLogFilter();
    }

    private void ChartGranularityChanged(object sender, RoutedEventArgs e)
    {
        UpdateChart();
    }

    private void ClearResponse_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ResponseText = string.Empty;
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        _allLogs.Clear();
        _viewModel.FilteredLogs.Clear();
        _viewModel.LogText = string.Empty;
        _viewModel.DisplayedLogCount = 0;
        UpdateChart();
    }

    private void AppendSystemLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] SYSTEM {message}{Environment.NewLine}";
        _viewModel.LogText = line + _viewModel.LogText;
        File.AppendAllText(_logFilePath, line, Encoding.UTF8);
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        _refreshTimer.Stop();
        StopServer();
        _httpClient.Dispose();
    }

    private void StopServer()
    {
        _serverCts?.Cancel();
        _listener?.Close();
        _serverCts?.Dispose();
        _serverCts = null;
        _listener = null;
        _viewModel.ServerRunning = false;
        _serverStartedAt = null;
        _viewModel.ServerState = "Server stopped";
        _viewModel.UptimeText = "Uptime: not started";
    }

    private bool IsLocalServerRequest(Uri uri)
    {
        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || uri.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ClientMessagePayload
    {
        public string Message { get; init; } = string.Empty;
    }
}
