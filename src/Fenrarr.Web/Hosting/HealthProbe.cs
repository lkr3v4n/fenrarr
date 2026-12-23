using System.Globalization;

namespace Fenrarr.Web.Hosting;

/// <summary>Asks a running Fenrarr in the same container whether it is healthy. The image has no curl.</summary>
public static class HealthProbe
{
    public const string Option = "--healthcheck";

    private const int DefaultPort = 8080;

    /// <param name="urls">Value of ASPNETCORE_URLS, which wins when set.</param>
    /// <param name="ports">Value of ASPNETCORE_HTTP_PORTS.</param>
    public static int FindPort(string? urls, string? ports)
    {
        if (!string.IsNullOrWhiteSpace(urls))
        {
            return BindingAddress.Parse(urls.Split(';')[0]).Port;
        }

        return int.TryParse(ports?.Split(';')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : DefaultPort;
    }

    /// <returns>0 when healthy and 1 otherwise, as Docker expects.</returns>
    public static async Task<int> RunAsync(int port)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            using var response = await client.GetAsync($"http://127.0.0.1:{port}/health");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return 1;
        }
    }
}
