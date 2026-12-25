using System;
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using UnityEngine.Networking;

internal sealed class BackendRequest : IDisposable
{
    private static readonly HttpClient Direct = new(new HttpClientHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false
    });

    private readonly string method;
    private readonly string body;
    private readonly string token;
    private CancellationTokenSource cancellation;

    public string Url { get; }
    public long Status { get; private set; }
    public string Text { get; private set; }
    public string Error { get; private set; }
    public bool Success => Status >= 200 && Status < 300 && Error == null;

    public BackendRequest(string url, string method, string body = null, string token = null)
    {
        Url = url;
        this.method = method;
        this.body = body;
        this.token = token;
    }

    public IEnumerator Send(int timeout)
    {
        var uri = new Uri(Url);
        if (uri.Scheme == "http" && uri.Host.StartsWith("26.", StringComparison.Ordinal)
            && IPAddress.TryParse(uri.Host, out _))
        {
            using var message = new HttpRequestMessage(new HttpMethod(method), uri);
            if (body != null)
                message.Content = new StringContent(body, Encoding.UTF8, "application/json");
            if (token != null)
                message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            message.Headers.ExpectContinue = false;
            cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
            var task = Direct.SendAsync(message, cancellation.Token);
            while (!task.IsCompleted)
                yield return null;
            if (task.IsCanceled || task.IsFaulted)
            {
                Error = task.IsCanceled ? "Direct connection timed out" : task.Exception.GetBaseException().Message;
                yield break;
            }
            using var response = task.Result;
            Status = (int)response.StatusCode;
            Text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                Error = $"HTTP {Status} {response.ReasonPhrase}";
            yield break;
        }

        using var request = new UnityWebRequest(Url, method);
        request.downloadHandler = new DownloadHandlerBuffer();
        if (body != null)
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
            request.SetRequestHeader("Content-Type", "application/json");
        }
        if (token != null)
            request.SetRequestHeader("Authorization", "Bearer " + token);
        request.timeout = timeout;
        yield return request.SendWebRequest();
        Status = request.responseCode;
        Text = request.downloadHandler.text;
        Error = request.error;
    }

    public void Dispose()
    {
        cancellation?.Cancel();
        cancellation?.Dispose();
    }
}
