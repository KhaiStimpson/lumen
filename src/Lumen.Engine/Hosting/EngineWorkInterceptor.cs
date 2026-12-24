using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Lumen.Engine.Hosting;

/// <summary>Counts every request as work until it is answered, except the streams the app watches for as long as it runs.</summary>
public sealed class EngineWorkInterceptor(EngineWork work) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        using IDisposable running = work.Begin();
        return await continuation(request, context).ConfigureAwait(false);
    }

    public override async Task ServerStreamingServerHandler<TRequest, TResponse>(TRequest request, IServerStreamWriter<TResponse> responseStream, ServerCallContext context, ServerStreamingServerMethod<TRequest, TResponse> continuation)
    {
        using IDisposable? running = context.Method.Contains("/Watch", StringComparison.Ordinal) ? null : work.Begin();
        await continuation(request, responseStream, context).ConfigureAwait(false);
    }
}
