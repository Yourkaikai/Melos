using System.Net.Http;
using System.Reflection;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>
/// 统一收敛 Lyricify 第三方 SDK 内部 <see cref="HttpClient"/> 的默认 100 秒超时，并在调用方提前取消/超时后观察后台遗留任务的异常，
/// 防止悬挂连接长期占用套接字或触发 <see cref="TaskScheduler.UnobservedTaskException"/>。
/// Caps Lyricify SDK's internal 100-second <see cref="HttpClient"/> timeouts and observes late faults on abandoned SDK tasks
/// so timed-out/cancelled requests neither hold sockets for 100s nor raise <see cref="TaskScheduler.UnobservedTaskException"/>.
/// </summary>
internal static class LyricifyHttpTimeoutConfig
{
    internal static readonly TimeSpan DefaultHttpTimeout = TimeSpan.FromSeconds(7);
    private static int _staticConfigured;

    internal static void EnsureConfigured(object? apiInstance = null)
    {
        if (Interlocked.CompareExchange(ref _staticConfigured, 1, 0) == 0)
        {
            TryCapHttpClientsOnType(typeof(Lyricify.Lyrics.Providers.Web.QQMusic.Api).BaseType, instance: null);
            TryCapHttpClientsOnType(typeof(Lyricify.Lyrics.Providers.Web.QQMusic.Api), instance: null);
            TryCapHttpClientsOnType(typeof(Lyricify.Lyrics.Decrypter.Krc.Helper), instance: null);
            TryCapHttpClientsOnType(typeof(Lyricify.Lyrics.Providers.Web.SodaMusic.Api), instance: null);
        }

        if (apiInstance is not null)
        {
            TryCapHttpClientsOnType(apiInstance.GetType(), apiInstance);
            TryCapHttpClientsOnType(apiInstance.GetType().BaseType, apiInstance);
        }
    }

    internal static Task<T> AwaitObservingFaultAsync<T>(
        Task<T> task,
        CancellationToken cancellationToken)
    {
        ObserveFault(task);
        return task.WaitAsync(cancellationToken);
    }

    internal static Task<T> AwaitObservingFaultAsync<T>(
        Task<T> task,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ObserveFault(task);
        return task.WaitAsync(timeout, cancellationToken);
    }

    internal static void ObserveFault(Task? task)
    {
        if (task is null)
            return;

        if (task.IsCompleted)
        {
            if (task.IsFaulted)
                _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static faulted => _ = faulted.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void TryCapHttpClientsOnType(Type? type, object? instance)
    {
        if (type is null)
            return;

        var flags = BindingFlags.Public | BindingFlags.NonPublic |
                    (instance is null ? BindingFlags.Static : BindingFlags.Instance | BindingFlags.Static);

        foreach (var field in type.GetFields(flags))
        {
            if (!typeof(HttpClient).IsAssignableFrom(field.FieldType))
                continue;

            try
            {
                if (field.GetValue(field.IsStatic ? null : instance) is HttpClient client)
                    TryCapTimeout(client);
            }
            catch
            {
            }
        }

        foreach (var property in type.GetProperties(flags))
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0 ||
                !typeof(HttpClient).IsAssignableFrom(property.PropertyType))
            {
                continue;
            }

            try
            {
                var getter = property.GetGetMethod(nonPublic: true);
                if (getter is null)
                    continue;
                if (getter.Invoke(getter.IsStatic ? null : instance, null) is HttpClient client)
                    TryCapTimeout(client);
            }
            catch
            {
            }
        }
    }

    // Lyricify 0.2.1 owns the handlers and exposes no factory. Apply the same
    // restrictions as our catalog client before the first SDK request on .NET 10.
    private static readonly FieldInfo? Handler = typeof(HttpMessageInvoker)
        .GetField("_handler", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static void TryCapTimeout(HttpClient client)
    {
        try
        {
            if (client.MaxResponseContentBufferSize > 4 * 1024 * 1024)
                client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
            if (client.Timeout > DefaultHttpTimeout)
            {
                client.Timeout = DefaultHttpTimeout;
            }
            if (Handler?.GetValue(client) is HttpClientHandler http)
            {
                if (http.UseCookies) http.UseCookies = false;
                if (http.AllowAutoRedirect) http.AllowAutoRedirect = false;
            }
            else if (Handler?.GetValue(client) is SocketsHttpHandler sockets)
            {
                if (sockets.UseCookies) sockets.UseCookies = false;
                if (sockets.AllowAutoRedirect) sockets.AllowAutoRedirect = false;
            }
        }
        catch (InvalidOperationException)
        {
            // HttpClient already sent its first request (or was disposed); per-call WaitAsync + ObserveFault still bounds callers.
        }
    }
}
