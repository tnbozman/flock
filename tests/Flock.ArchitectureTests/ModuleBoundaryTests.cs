using System.Reflection;
using Flock.BuildingBlocks.Modules;
using Flock.Host;
using NetArchTest.Rules;

namespace Flock.ArchitectureTests;

/// <summary>
/// The rules that keep flock a modular monolith. They read every module from
/// <see cref="ModuleCatalog"/>, so a new module is checked without editing this file.
/// </summary>
public sealed class ModuleBoundaryTests
{
    private static readonly string[] InternalLayers = ["Controllers", "Services", "Data", "Integration"];

    public static TheoryData<string> Modules()
    {
        var data = new TheoryData<string>();
        foreach (var module in ModuleCatalog.All)
        {
            data.Add(module.GetType().Namespace!);
        }

        return data;
    }

    private static Assembly AssemblyOf(string moduleNamespace) =>
        ModuleCatalog.All.Single(m => m.GetType().Namespace == moduleNamespace).GetType().Assembly;

    private static Assembly ContractsOf(string moduleNamespace) =>
        Assembly.Load(moduleNamespace + ".Contracts");

    private static void AssertPasses(TestResult result, string rule) =>
        Assert.True(result.IsSuccessful, $"{rule}: {string.Join(", ", result.FailingTypeNames ?? [])}");

    [Theory]
    [MemberData(nameof(Modules))]
    public void Modules_only_use_other_modules_through_their_contracts(string module)
    {
        var forbidden = ModuleCatalog.All
            .Select(m => m.GetType().Namespace!)
            .Where(ns => ns != module)
            .SelectMany(ns => InternalLayers.Select(layer => $"{ns}.{layer}").Append(ns + "Module"))
            .ToArray();
        if (forbidden.Length == 0)
        {
            return;
        }

        AssertPasses(
            Types.InAssembly(AssemblyOf(module)).ShouldNot().HaveDependencyOnAny(forbidden).GetResult(),
            $"{module} reaches into another module");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Controllers_never_touch_the_data_layer(string module)
    {
        AssertPasses(
            Types.InAssembly(AssemblyOf(module)).That().ResideInNamespace($"{module}.Controllers")
                .ShouldNot().HaveDependencyOnAny($"{module}.Data", "Microsoft.EntityFrameworkCore").GetResult(),
            "controllers must go through services");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Services_use_repositories_not_EF_Core(string module)
    {
        AssertPasses(
            Types.InAssembly(AssemblyOf(module)).That().ResideInNamespace($"{module}.Services")
                .ShouldNot().HaveDependencyOn("Microsoft.EntityFrameworkCore").GetResult(),
            "services must use the module's repositories");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Modules_stay_database_provider_agnostic(string module)
    {
        AssertPasses(
            Types.InAssembly(AssemblyOf(module)).ShouldNot()
                .HaveDependencyOnAny("Npgsql", "Microsoft.EntityFrameworkCore.SqlServer", "Microsoft.Data.SqlClient").GetResult(),
            "only Flock.Host chooses the database provider");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Contracts_expose_no_module_internals(string module)
    {
        AssertPasses(
            Types.InAssembly(ContractsOf(module)).ShouldNot()
                .HaveDependencyOnAny(InternalLayers.Select(l => $"{module}.{l}").ToArray()).GetResult(),
            "contracts must stand alone");
    }

    [Fact]
    public void Building_blocks_know_nothing_about_modules()
    {
        AssertPasses(
            Types.InAssembly(typeof(IModule).Assembly).ShouldNot().HaveDependencyOn("Flock.Modules").GetResult(),
            "building blocks must not depend on modules");
    }

    [Fact]
    public void Every_module_names_its_own_schema()
    {
        var names = ModuleCatalog.All.Select(m => m.Name).ToList();

        Assert.All(names, n => Assert.Matches("^[a-z][a-z0-9_]*$", n));
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Every_endpoint_says_who_may_call_it(string module)
    {
        var unguarded = AssemblyOf(module).GetTypes()
            .Where(t => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !Guarded(t) && !Guarded(m))
                .Select(m => $"{t.Name}.{m.Name}"))
            .ToList();

        Assert.True(unguarded.Count == 0, $"add [Authorize(Policy = ...)] or [AllowAnonymous]: {string.Join(", ", unguarded)}");

        static bool Guarded(MemberInfo member) =>
            member.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), inherit: true) ||
            member.IsDefined(typeof(Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute), inherit: true);
    }

    private static string[] ProviderAssemblies()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        ProviderCatalog.Register(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        return [.. services
            .Where(d => d.ServiceType == typeof(Flock.Providers.Sdk.IEcosystemProvider))
            .Select(d => d.ImplementationType!.Assembly.GetName().Name!)];
    }

    public static TheoryData<string> Providers() => new(ProviderAssemblies());

    [Theory]
    [MemberData(nameof(Providers))]
    public void Providers_stand_alone_on_the_sdk(string provider)
    {
        AssertPasses(
            Types.InAssembly(Assembly.Load(provider)).ShouldNot()
                .HaveDependencyOnAny("Flock.Modules", "Flock.BuildingBlocks", "Flock.Host").GetResult(),
            "providers are packages built only on Flock.Providers.Sdk");
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void Modules_never_depend_on_a_particular_provider(string module)
    {
        var concrete = ProviderAssemblies();

        AssertPasses(
            Types.InAssembly(AssemblyOf(module)).ShouldNot().HaveDependencyOnAny(concrete).GetResult(),
            "modules see providers only through Flock.Providers.Sdk");
    }

    [Fact]
    public void Only_the_host_and_the_migrations_reference_modules()
    {
        var modules = ModuleCatalog.All.Select(m => m.GetType().Assembly.GetName().Name!).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([typeof(ModuleCatalog).Assembly]);
        var offenders = new List<string>();
        while (pending.TryDequeue(out var assembly))
        {
            var name = assembly.GetName().Name!;
            if (!seen.Add(name))
            {
                continue;
            }

            var references = assembly.GetReferencedAssemblies().Where(r => r.Name!.StartsWith("Flock.", StringComparison.Ordinal)).ToList();
            var allowed = name == "Flock.Host" || name.StartsWith("Flock.Migrations.", StringComparison.Ordinal);
            offenders.AddRange(references.Where(r => modules.Contains(r.Name!) && !allowed).Select(r => $"{name} -> {r.Name}"));
            foreach (var reference in references)
            {
                pending.Enqueue(Assembly.Load(reference));
            }
        }

        Assert.True(offenders.Count == 0, $"only Flock.Host and src/Migrations may reference modules: {string.Join(", ", offenders)}");
    }
}
