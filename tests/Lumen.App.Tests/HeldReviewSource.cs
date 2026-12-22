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
        if (Hold(targetMethod!.Name, arguments) is not { } gate)
        {
            return targetMethod.Invoke(_inner, arguments);
        }

        MethodInfo held = typeof(HeldReviewSource).GetMethod(nameof(AfterAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(targetMethod.ReturnType.GetGenericArguments()[0]);
        return held.Invoke(null, [gate, targetMethod, _inner, arguments]);
    }

    private static async Task<T> AfterAsync<T>(Task gate, MethodInfo method, IReviewSource inner, object?[] args)
    {
        await gate;
        return await (Task<T>)method.Invoke(inner, args)!;
    }
}
