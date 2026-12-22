using System.Reflection;
using Lumen.App.Services;

namespace Lumen.App.Tests;

/// <summary>
/// Any source, with the replies to chosen calls held back until the test lets them go: for what happens when an older
/// request answers after a newer one. <see cref="Hold"/> sees the method's name and arguments; null lets it through.
/// </summary>
public class HeldReviewSource : DispatchProxy
{
    private IReviewSource _inner = null!;

    public Func<string, object?[], Task?> Hold { get; set; } = (_, _) => null;

    /// <summary>Changes a reply before the app sees it, given the method's name.</summary>
    public Func<string, object, object> Change { get; set; } = (_, reply) => reply;

    public static (IReviewSource Source, HeldReviewSource Control) Around(IReviewSource inner)
    {
        IReviewSource proxy = Create<IReviewSource, HeldReviewSource>();
        HeldReviewSource control = (HeldReviewSource)(object)proxy;
        control._inner = inner;
        return (proxy, control);
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        object?[] arguments = args ?? [];
        Task? gate = Hold(targetMethod!.Name, arguments);
        if (!targetMethod.ReturnType.IsGenericType || targetMethod.ReturnType.GetGenericTypeDefinition() != typeof(Task<>))
        {
            return targetMethod.Invoke(_inner, arguments);
        }

        MethodInfo held = typeof(HeldReviewSource).GetMethod(nameof(AfterAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(targetMethod.ReturnType.GetGenericArguments()[0]);
        return held.Invoke(null, [gate ?? Task.CompletedTask, targetMethod, this, arguments]);
    }

    private static async Task<T> AfterAsync<T>(Task gate, MethodInfo method, HeldReviewSource source, object?[] args)
    {
        await gate;
        T reply = await (Task<T>)method.Invoke(source._inner, args)!;
        return (T)source.Change(method.Name, reply!);
    }
}
