using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;

namespace ChatCore.IntegrationTests;

/// <summary>Stands before a port and fails where a test wants it, as when the connection is lost for a moment.</summary>
internal sealed class Interrupted<TPort>(Func<string, bool> fails)
    where TPort : class
{
    public Interrupted(Func<bool> fails)
        : this(_ => fails())
    {
    }

    public TPort Around(TPort inner)
    {
        var port = DispatchProxy.Create<TPort, Proxy<TPort>>();
        var proxy = (Proxy<TPort>)(object)port;
        (proxy.Inner, proxy.Fails) = (inner, fails);
        return port;
    }
}

// Not sealed and with a constructor without parameters: DispatchProxy derives from it.
public class Proxy<TPort> : DispatchProxy
    where TPort : class
{
    public TPort Inner { get; set; } = null!;

    public Func<string, bool> Fails { get; set; } = _ => false;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (Fails(targetMethod!.Name))
        {
            throw new TimeoutException("The connection was lost");
        }

        try
        {
            return targetMethod.Invoke(Inner, args);
        }
        catch (TargetInvocationException exception)
        {
            ExceptionDispatchInfo.Throw(exception.InnerException!);
            throw;
        }
    }
}

internal static class Decoration
{
    public static void Decorate<TPort>(this IServiceCollection services, Func<TPort, TPort> around)
        where TPort : class
    {
        var original = services.Last(service => service.ServiceType == typeof(TPort));
        services.Remove(original);
        services.AddSingleton(provider => around(
            (TPort)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!)));
    }
}
