using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;
using Newtonsoft.Json;
using XYVR.API.Audit;
using XYVR.Core;

namespace XYVR.AccountAuthority.Resonite;

internal class ResoniteSignalRClient(NetworkUsage networkUsage)
{
    private HubConnection? _connection;
    
    public event StatusUpdate? OnStatusUpdate;
    public delegate Task StatusUpdate(UserStatusUpdate statusUpdate);
    
    public event SessionUpdate? OnSessionUpdate;
    public delegate Task SessionUpdate(SessionUpdateJsonObject sessionUpdate);

    public event Func<Task>? OnReconnected;

    public async Task StartAsync(ResoniteAuthStorage authStorage__sensitive)
    {
        _connection = new HubConnectionBuilder()
            .WithUrl(AuditUrls.ResoniteHubUrl, options =>
            {
                options.Headers.Add("Authorization", $"res {authStorage__sensitive.userId}:{authStorage__sensitive.token}");
                options.HttpMessageHandlerFactory = _ => networkUsage.NewHttpHandler(options.Cookies);
                options.WebSocketFactory = async (context, cancellationToken) =>
                {
                    var webSocket = new ClientWebSocket();
                    // The connection outlives this: disposing of the handler only closes idle connections.
                    using var http = new HttpMessageInvoker(networkUsage.NewHttpHandler(options.Cookies));
                    try
                    {
                        webSocket.Options.SetRequestHeader("User-Agent", XYVRValues.UserAgent);
                        foreach (var (name, value) in context.Options.Headers) webSocket.Options.SetRequestHeader(name, value);
                        await webSocket.ConnectAsync(context.Uri, http, cancellationToken);
                        return webSocket;
                    }
                    catch
                    {
                        webSocket.Dispose();
                        throw;
                    }
                };
            })
            .WithAutomaticReconnect(new XYVRSignalRRetryPolicy())
            .Build();
        
        // FIXME: Enabling this causes our app to get blasted in the face with 50KB worth
        // of JSON data per second (0.4Mbps). This can't possibly be right
        // This traffic even happens when not subscribed to it. Let's not make it worse by 
        // having to deserialize its contents.
        // FIXME: Replace this with on-demand requests to the Resonite API whenever we have
        // a hash we can't resolve with the currently known session.
        _connection.On<object>("ReceiveSessionUpdate", OnReceiveSessionUpdate);
        
        _connection.On<object>("ReceiveStatusUpdate", OnReceiveStatusUpdate);
        
        _connection.Closed += WhenConnectionClosed;
        _connection.Reconnecting += WhenReconnecting;
        _connection.Reconnected += WhenReconnected;

        await _connection.StartAsync();
    }

    public async Task StopAsync()
    {
        if (_connection == null) return;
        
        await _connection.StopAsync();
        await _connection.DisposeAsync();
        _connection = null;
    }

    public async Task SubmitRequestStatus(string? userId = null, bool weAreInvisible = false)
    {
        EnsureConnected();

        await _connection!.SendAsync("RequestStatus", userId, weAreInvisible);
    }

    public async Task ListenOnContact(string userId)
    {
        EnsureConnected();

        await _connection!.SendAsync("ListenOnContact", userId);
    }

    public async Task ListenOnKey(string key)
    {
        EnsureConnected();

        await _connection!.SendAsync("ListenOnKey", key);
    }

    private void EnsureConnected()
    {
        if (_connection == null) throw new InvalidOperationException("Not connected");
    }

    private async Task OnReceiveStatusUpdate(object statusUpdate)
    {
        try
        {
            var rawText = ((JsonElement)statusUpdate).GetRawText();
            var obj = XYVRSerializationUtils.LogDeserializeOrNull<UserStatusUpdate>(this, rawText);
            if (obj == null)
            {
                XYVRLogging.ErrorWriteLine(this, "Failed to deserialize a status update.");
                return;
            }
        
            if (OnStatusUpdate != null) await OnStatusUpdate.Invoke(obj);
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private async Task OnReceiveSessionUpdate(object sessionUpdate)
    {
        try
        {
            var rawText = ((JsonElement)sessionUpdate).GetRawText();
            var obj = XYVRSerializationUtils.LogDeserializeOrNull<SessionUpdateJsonObject>(this, rawText);
            if (obj == null)
            {
                XYVRLogging.ErrorWriteLine(this, "Failed to deserialize a session update.");
                return;
            }

            if (OnSessionUpdate != null) await OnSessionUpdate.Invoke(obj);
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private Task WhenConnectionClosed(Exception? exception)
    {
        try
        {
            // The polling monitor closes a connection every minute; only unexpected closures are worth a line.
            if (exception != null) XYVRLogging.WriteLine(this, $"Connection closed. Exception: {exception.Message}");
            return Task.CompletedTask;
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private Task WhenReconnecting(Exception? exception)
    {
        try
        {
            XYVRLogging.WriteLine(this, $"Reconnecting... Exception?: {exception?.Message}");
            return Task.CompletedTask;
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }

    private async Task WhenReconnected(string? connectionId)
    {
        try
        {
            XYVRLogging.WriteLine(this, $"Reconnected with connection ID: {connectionId}");
            if (OnReconnected != null) await OnReconnected?.Invoke();
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            throw;
        }
    }
    
    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public async ValueTask DisposeAsync()
    {
        if (_connection == null) return;
        
        await _connection.DisposeAsync();
    }
}

internal class XYVRSignalRRetryPolicy : IRetryPolicy
{
    public TimeSpan? NextRetryDelay(RetryContext retryContext)
    {
        var previousRetryCount = retryContext.PreviousRetryCount;
        return RetryHttpClientHelper.NextRetryDelay((int)previousRetryCount);
    }
}