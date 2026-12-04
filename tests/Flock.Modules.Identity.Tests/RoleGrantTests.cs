using Flock.Modules.Identity.Contracts;

namespace Flock.Modules.Identity.Tests;

/// <summary>The five jobs people do in flock, and what each may do. Duties stay separate.</summary>
public sealed class RoleGrantTests
{
    [Theory]
    [InlineData(FlockRoles.SuperAdmin, new[] { FlockPolicies.Administer, FlockPolicies.Audit, FlockPolicies.CountFlock, FlockPolicies.Evidence, FlockPolicies.ManageSecrets, FlockPolicies.ReadFlock, FlockPolicies.SbomWrite })]
    [InlineData(FlockRoles.Admin, new[] { FlockPolicies.Administer, FlockPolicies.Audit, FlockPolicies.CountFlock, FlockPolicies.Evidence, FlockPolicies.ReadFlock, FlockPolicies.SbomWrite })]
    [InlineData(FlockRoles.TeamLead, new[] { FlockPolicies.Note, FlockPolicies.ReadFlock, FlockPolicies.Request, FlockPolicies.Review, FlockPolicies.SbomWrite })]
    [InlineData(FlockRoles.CyberLead, new[] { FlockPolicies.Assess, FlockPolicies.Audit, FlockPolicies.CountFlock, FlockPolicies.Evidence, FlockPolicies.Note, FlockPolicies.ReadFlock })]
    [InlineData(FlockRoles.Developer, new[] { FlockPolicies.Note, FlockPolicies.ReadFlock, FlockPolicies.Request })]
    [InlineData(FlockRoles.Reader, new[] { FlockPolicies.ReadFlock })]
    [InlineData(FlockRoles.EvidenceCollector, new[] { FlockPolicies.Evidence })]
    public void Each_role_grants_exactly_its_duties(string role, string[] expected) =>
        Assert.Equal(expected, FlockPolicies.For([role]));

    [Fact]
    public void Only_a_super_admin_manages_keys_and_vaults() =>
        Assert.Equal([FlockRoles.SuperAdmin], FlockPolicies.Grants[FlockPolicies.ManageSecrets]);

    [Fact]
    public void Owning_the_keys_doesnt_approve_packages_or_assess_risk()
    {
        var granted = FlockPolicies.For([FlockRoles.SuperAdmin, FlockRoles.Admin]);
        Assert.DoesNotContain(FlockPolicies.Review, granted);
        Assert.DoesNotContain(FlockPolicies.Assess, granted);
    }

    [Fact]
    public void An_evidence_collector_reads_evidence_and_nothing_else_not_even_the_flock()
    {
        Assert.Equal([FlockPolicies.Evidence], FlockPolicies.For([FlockRoles.EvidenceCollector]));
        Assert.DoesNotContain(FlockRoles.EvidenceCollector, FlockRoles.People);
    }

    [Fact]
    public void Roles_combine()
    {
        Assert.Equal(
            [FlockPolicies.Assess, FlockPolicies.Audit, FlockPolicies.CountFlock, FlockPolicies.Evidence, FlockPolicies.Note, FlockPolicies.ReadFlock, FlockPolicies.Request, FlockPolicies.Review, FlockPolicies.SbomWrite],
            FlockPolicies.For([FlockRoles.TeamLead, FlockRoles.CyberLead]));
    }

    [Fact]
    public void No_role_and_unknown_values_grant_nothing()
    {
        Assert.Empty(FlockPolicies.For([]));
        Assert.Empty(FlockPolicies.For(["flock.root", "Flock.Super-Admin", "admin"]));
    }

    [Fact]
    public void Every_role_is_granted_something_and_every_grant_names_a_real_role()
    {
        Assert.All(FlockRoles.All, role => Assert.NotEmpty(FlockPolicies.For([role])));
        Assert.All(FlockPolicies.Grants.Values.SelectMany(r => r), role => Assert.Contains(role, FlockRoles.All));
    }
}
