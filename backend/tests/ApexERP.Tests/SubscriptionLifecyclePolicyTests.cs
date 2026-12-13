using ApexERP.API.Controllers;
using Xunit;

namespace ApexERP.Tests;

public sealed class SubscriptionLifecyclePolicyTests
{
    [Theory]
    [InlineData("Trial", "Active", true)]
    [InlineData("Trial", "Suspended", true)]
    [InlineData("Trial", "Cancelled", true)]
    [InlineData("Active", "Suspended", true)]
    [InlineData("Active", "Cancelled", true)]
    [InlineData("Suspended", "Active", true)]
    [InlineData("Suspended", "Cancelled", true)]
    [InlineData("Cancelled", "Active", true)]
    [InlineData("Active", "Trial", false)]
    [InlineData("Cancelled", "Trial", false)]
    [InlineData("Cancelled", "Suspended", false)]
    [InlineData("Cancelled", "Cancelled", false)]
    [InlineData("Unknown", "Active", false)]
    public void Subscription_state_transitions_follow_the_lifecycle_matrix(
        string current, string target, bool expected)
    {
        Assert.Equal(expected, PlatformAdministrationController.CanTransitionSubscription(current, target));
    }


    [Theory]
    [InlineData("renewal-2026-001", true)]
    [InlineData("a1234567", true)]
    [InlineData("ABC_1234:xyz", true)]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("bad key 123", false)]
    [InlineData("bad/key/123", false)]
    [InlineData("this-key-is-deliberately-longer-than-one-hundred-and-twenty-eight-characters-this-key-is-deliberately-longer-than-one-hundred-and-twenty-eight-characters", false)]
    public void Renewal_idempotency_keys_are_bounded_and_header_safe(string key, bool expected)
    {
        Assert.Equal(expected, OrganisationManagementController.IsValidRenewalIdempotencyKey(key));
    }

    [Theory]
    [InlineData("Queued", "Dispatched", true)]
    [InlineData("Dispatching", "Running", true)]
    [InlineData("Dispatched", "Succeeded", true)]
    [InlineData("Running", "Failed", true)]
    [InlineData("Running", "Running", true)]
    [InlineData("Succeeded", "Running", false)]
    [InlineData("Failed", "Succeeded", false)]
    [InlineData("Cancelled", "Dispatched", false)]
    [InlineData("Queued", "Succeeded", false)]
    public void Lifecycle_job_transitions_prevent_regression_and_terminal_rewrites(
        string current, string target, bool expected)
    {
        Assert.Equal(expected, PlatformAdministrationController.CanTransitionLifecycleJob(current, target));
    }
}
