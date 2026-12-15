using System.Linq;

using ArchUnitNET.Domain;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;

using MpvNet;
using MpvNet.Windows.WinForms;

using Xunit;

using static ArchUnitNET.Fluent.ArchRuleDefinition;

public sealed class ArchitectureTests
{
    static readonly Architecture Architecture = new ArchLoader()
        .LoadAssemblies(typeof(AppClass).Assembly, typeof(MainForm).Assembly)
        .Build();

    static void RequireTypes(IObjectProvider<IType> selection, params System.Type[] expected)
    {
        var names = selection.GetObjects(Architecture).Where(t => !t.IsStub).Select(t => t.FullName).ToArray();
        Assert.NotEmpty(names);
        foreach (var type in expected)
            Assert.Contains(type.FullName, names);
    }

    [Fact]
    public void NativeCodeDoesNotDependOnApplicationHelpers()
    {
        var nativeTypes = Types().That().ResideInNamespace("MpvNet.Native");
        var helpers = Types().That().ResideInNamespace("MpvNet.Help");
        RequireTypes(nativeTypes, typeof(MpvNet.Native.LibMpv));
        RequireTypes(helpers, typeof(MpvNet.Help.FileHelp));
        nativeTypes.Should().NotDependOnAny(helpers).Check(Architecture);
    }

    [Fact]
    public void ExtensionMethodsDoNotDependOnPlayerIntegration()
    {
        var extensions = Types().That().ResideInNamespace("MpvNet.Extensions");
        var integration = Types().That().Are(typeof(MainPlayer), typeof(MpvClient));
        RequireTypes(extensions, typeof(MpvNet.Extensions.StringExtensions), typeof(MpvNet.Extensions.PathStringExtensions),
            typeof(MpvNet.Extensions.ObjectExtensions));
        RequireTypes(integration, typeof(MainPlayer), typeof(MpvClient));
        extensions.Should().NotDependOnAny(integration).Check(Architecture);
    }

    [Fact]
    public void CoreDoesNotDependOnWindowsFrontend()
    {
        var core = Types().That().ResideInAssembly(typeof(AppClass).Assembly);
        var windows = Types().That().ResideInAssembly(typeof(MainForm).Assembly);
        RequireTypes(core, typeof(MainPlayer), typeof(MpvClient), typeof(ExtensionService), typeof(IExtension));
        RequireTypes(windows, typeof(MainForm));
        core.Should().NotDependOnAny(windows).Check(Architecture);
    }

    [Fact]
    public void DependencyRuleDetectsKnownFrontendDependency()
    {
        var form = Types().That().Are(typeof(MainForm));
        var integration = Types().That().Are(typeof(MainPlayer), typeof(MpvClient));
        RequireTypes(form, typeof(MainForm));
        RequireTypes(integration, typeof(MainPlayer), typeof(MpvClient));
        Assert.False(form.Should().NotDependOnAny(integration).HasNoViolations(Architecture));
    }
}
