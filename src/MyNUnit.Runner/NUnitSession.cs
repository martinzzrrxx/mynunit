using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Xml.Linq;

namespace MyNUnit.Runner;

internal sealed class NUnitSession
{
    private readonly Func<string> load;
    private readonly Func<string, string> explore;
    private readonly Func<Action<string>, string, string> run;
    private readonly Func<object?> getCurrentTestContext;
    private readonly PropertyInfo testProperty;
    private readonly PropertyInfo testIdProperty;
    private readonly Func<Exception, bool, string>? buildFailureMessage;
    private readonly Func<Exception, string>? buildFailureStack;

    public NUnitSession(string assemblyPath)
    {
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException("Test assembly was not found.", assemblyPath);

        var directory = Path.GetDirectoryName(assemblyPath)!;
        var frameworkPath = Path.Combine(directory, "nunit.framework.dll");
        if (!File.Exists(frameworkPath))
            throw new FileNotFoundException("Place the suite's nunit.framework.dll next to the test assembly.", frameworkPath);

        var version = AssemblyName.GetAssemblyName(frameworkPath).Version;
        if (version?.Major is not 3)
            throw new NotSupportedException($"This prototype expects NUnit 3. Found {version}.");

        Directory.SetCurrentDirectory(directory);
        var context = new TestLoadContext(assemblyPath);
        var framework = context.LoadFromAssemblyPath(frameworkPath);
        var testAssembly = context.LoadFromAssemblyPath(assemblyPath);
        var controllerType = framework.GetType("NUnit.Framework.Api.FrameworkController", throwOnError: true)!;
        // Flush each start and finish before the next test can terminate the process.
        var settings = new Hashtable { ["SynchronousEvents"] = true };
        var controller = Activator.CreateInstance(controllerType, testAssembly, "1", settings)!;

        load = Bind<Func<string>>("LoadTests", Type.EmptyTypes);
        explore = Bind<Func<string, string>>("ExploreTests", [typeof(string)]);
        run = Bind<Func<Action<string>, string, string>>("RunTests", [typeof(Action<string>), typeof(string)]);

        var testContext = framework.GetType("NUnit.Framework.TestContext", throwOnError: true)!;
        // CreateDelegate supports covariance for its reference-type return value.
        getCurrentTestContext = testContext.GetProperty("CurrentContext")!.GetMethod!.CreateDelegate<Func<object?>>();
        testProperty = testContext.GetProperty("Test")!;
        testIdProperty = testProperty.PropertyType.GetProperty("ID")!;
        var exceptionHelper = framework.GetType("NUnit.Framework.Internal.ExceptionHelper");
        buildFailureMessage = exceptionHelper?.GetMethod("BuildMessage", [typeof(Exception), typeof(bool)])
            ?.CreateDelegate<Func<Exception, bool, string>>();
        buildFailureStack = exceptionHelper?.GetMethod("BuildStackTrace", [typeof(Exception)])
            ?.CreateDelegate<Func<Exception, string>>();

        T Bind<T>(string name, Type[] parameters) where T : Delegate =>
            controllerType.GetMethod(name, parameters)!.CreateDelegate<T>(controller);
    }

    public void LoadTests()
    {
        var root = XElement.Parse(load());
        if ((string?)root.Attribute("runstate") == "NotRunnable")
        {
            var reason = root.Element("properties")?.Elements("property").FirstOrDefault(
                property => (string?)property.Attribute("name") == "_SKIPREASON");
            throw new InvalidOperationException((string?)reason?.Attribute("value") ?? "NUnit could not load the test assembly.");
        }
    }

    public string Explore(string filter) => explore(filter);

    public string Run(Action<string> onEvent, string filter) => run(onEvent, filter);

    public TraceListener CaptureTrace(Action<string, string?> write)
    {
        var listener = new TestTraceListener(message => write(message, GetCurrentTestId()));
        Trace.Listeners.Add(listener);
        return listener;
    }

    public FailureCodeCapture? CaptureFailureCodes() =>
        buildFailureMessage is { } message && buildFailureStack is { } stack
            ? new FailureCodeCapture(GetCurrentTestId, exception => message(exception, false), stack)
            : null;

    private string? GetCurrentTestId()
    {
        var context = getCurrentTestContext();
        var test = context is null ? null : testProperty.GetValue(context);
        return test is null ? null : (string?)testIdProperty.GetValue(test);
    }

    private sealed class TestLoadContext(string assemblyPath) : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver resolver = new(assemblyPath);
        private readonly string directory = Path.GetDirectoryName(assemblyPath)!;

        protected override Assembly? Load(AssemblyName name)
        {
            var path = resolver.ResolveAssemblyToPath(name);
            if (path is null)
            {
                var adjacentPath = Path.Combine(directory, name.Name + ".dll");
                path = File.Exists(adjacentPath) ? adjacentPath : null;
            }

            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string name)
        {
            var path = resolver.ResolveUnmanagedDllToPath(name);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }

    private sealed class TestTraceListener(Action<string> write) : TraceListener
    {
        public override void Write(string? message)
        {
            if (message is not null)
                write(message);
        }

        public override void WriteLine(string? message) => write((message ?? "") + Environment.NewLine);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Trace.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }
}
