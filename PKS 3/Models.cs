using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PKS_3;

public class BindableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return false;
        }

        storage = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    protected void RaisePropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class MessageRecord
{
    public Guid Id { get; init; }

    public string Message { get; init; } = string.Empty;

    public DateTime CreatedAt { get; init; }
}

public sealed class RequestLogEntry
{
    public DateTime Timestamp { get; init; }

    public string Direction { get; init; } = string.Empty;

    public string Method { get; init; } = string.Empty;

    public string Url { get; init; } = string.Empty;

    public string Headers { get; init; } = string.Empty;

    public string Body { get; init; } = string.Empty;

    public int StatusCode { get; init; }

    public long DurationMs { get; init; }

    public string Summary =>
        $"[{Timestamp:HH:mm:ss}] {Direction} {Method} {Url} => {StatusCode} ({DurationMs} ms){Environment.NewLine}" +
        $"Headers: {Headers}{Environment.NewLine}" +
        $"Body: {Body}{Environment.NewLine}";
}

public sealed class StatsItem
{
    public string Metric { get; init; } = string.Empty;

    public string Value { get; init; } = string.Empty;
}

public sealed class ChartPoint
{
    public string Label { get; init; } = string.Empty;

    public int Count { get; init; }

    public double Height { get; init; }
}

public sealed class MainViewModel : BindableBase
{
    private string _serverPort = "8080";
    private string _serverUrl = "http://localhost:8080/";
    private string _clientUrl = "https://jsonplaceholder.typicode.com/posts";
    private string _requestTarget = "External API";
    private string _selectedMethod = "GET";
    private string _requestBody = "{ \"message\": \"Привет от клиента\" }";
    private string _responseText = string.Empty;
    private string _logText = string.Empty;
    private string _selectedLogMethod = "All";
    private string _selectedLogStatus = "All";
    private string _selectedChartGranularity = "Minute";
    private string _serverState = "Сервер не запущен";
    private string _uptimeText = "Uptime: not started";
    private string _logFilePath = string.Empty;
    private string _totalRequestsText = "0";
    private string _averageProcessingText = "0 ms";
    private string _getRequestsText = "0";
    private string _postRequestsText = "0";
    private int _displayedLogCount;
    private bool _onlyErrors;
    private bool _serverRunning;

    public string ServerPort
    {
        get => _serverPort;
        set => SetProperty(ref _serverPort, value);
    }

    public string ClientUrl
    {
        get => _clientUrl;
        set => SetProperty(ref _clientUrl, value);
    }

    public string ServerUrl
    {
        get => _serverUrl;
        set => SetProperty(ref _serverUrl, value);
    }

    public string RequestTarget
    {
        get => _requestTarget;
        set => SetProperty(ref _requestTarget, value);
    }

    public string SelectedMethod
    {
        get => _selectedMethod;
        set => SetProperty(ref _selectedMethod, value);
    }

    public string RequestBody
    {
        get => _requestBody;
        set => SetProperty(ref _requestBody, value);
    }

    public string ResponseText
    {
        get => _responseText;
        set => SetProperty(ref _responseText, value);
    }

    public string LogText
    {
        get => _logText;
        set => SetProperty(ref _logText, value);
    }

    public string SelectedLogMethod
    {
        get => _selectedLogMethod;
        set => SetProperty(ref _selectedLogMethod, value);
    }

    public string SelectedLogStatus
    {
        get => _selectedLogStatus;
        set => SetProperty(ref _selectedLogStatus, value);
    }

    public string SelectedChartGranularity
    {
        get => _selectedChartGranularity;
        set => SetProperty(ref _selectedChartGranularity, value);
    }

    public string ServerState
    {
        get => _serverState;
        set => SetProperty(ref _serverState, value);
    }

    public string UptimeText
    {
        get => _uptimeText;
        set => SetProperty(ref _uptimeText, value);
    }

    public string LogFilePath
    {
        get => _logFilePath;
        set => SetProperty(ref _logFilePath, value);
    }

    public string TotalRequestsText
    {
        get => _totalRequestsText;
        set => SetProperty(ref _totalRequestsText, value);
    }

    public string AverageProcessingText
    {
        get => _averageProcessingText;
        set => SetProperty(ref _averageProcessingText, value);
    }

    public string GetRequestsText
    {
        get => _getRequestsText;
        set => SetProperty(ref _getRequestsText, value);
    }

    public string PostRequestsText
    {
        get => _postRequestsText;
        set => SetProperty(ref _postRequestsText, value);
    }

    public int DisplayedLogCount
    {
        get => _displayedLogCount;
        set => SetProperty(ref _displayedLogCount, value);
    }

    public bool OnlyErrors
    {
        get => _onlyErrors;
        set => SetProperty(ref _onlyErrors, value);
    }

    public bool ServerRunning
    {
        get => _serverRunning;
        set => SetProperty(ref _serverRunning, value);
    }

    public ObservableCollection<string> Methods { get; } = ["GET", "POST"];

    public ObservableCollection<string> LogMethods { get; } = ["All", "GET", "POST"];

    public ObservableCollection<string> LogStatuses { get; } = ["All", "2xx", "4xx", "5xx"];

    public ObservableCollection<string> ChartGranularities { get; } = ["Minute", "Hour"];

    public ObservableCollection<RequestLogEntry> FilteredLogs { get; } = [];

    public ObservableCollection<StatsItem> Statistics { get; } = [];

    public ObservableCollection<ChartPoint> ChartPoints { get; } = [];
}
