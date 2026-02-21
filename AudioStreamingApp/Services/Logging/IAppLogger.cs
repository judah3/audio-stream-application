namespace AudioStreamingApp.Services.Logging;

public interface IAppLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);
    void Error(Exception exception, string message);
}
