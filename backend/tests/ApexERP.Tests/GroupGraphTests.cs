using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests
{
    public class GroupGraphTests
    {
        // A (parent) <- B <- C ;  D is an unrelated company (another tenant).
        private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid(), E = Guid.NewGuid();

        private static void AssertSameMembers(IEnumerable<Guid> expected, IEnumerable<Guid> actual) =>
            Assert.Equal(expected.OrderBy(g => g).ToList(), actual.OrderBy(g => g).ToList());

        private static Dictionary<Guid, Guid?> Map() => new()
        {
            [A] = null, [B] = A, [C] = B, [D] = null, [E] = null
        };

        [Fact]
        public void Effective_group_ownership_compounds_indirect_subsidiary_percentages()
        {
            var parent = new Company { Id = A };
            var subsidiary = new Company { Id = B, ParentCompanyId = A, OwnershipPercentage = 80m };
            var grandchild = new Company { Id = C, ParentCompanyId = B, OwnershipPercentage = 70m };

            Assert.Equal(0.80m, ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                new[] { parent, subsidiary, grandchild }, A, B));
            Assert.Equal(0.56m, ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                new[] { parent, subsidiary, grandchild }, A, C));
        }

        [Fact]
        public void Effective_group_ownership_rejects_incomplete_or_invalid_chains()
        {
            var parent = new Company { Id = A };
            var missing = new Company { Id = B, ParentCompanyId = A };
            var invalid = new Company { Id = C, ParentCompanyId = A, OwnershipPercentage = 101m };

            Assert.Null(ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                new[] { parent, missing }, A, B));
            Assert.Null(ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                new[] { parent, invalid }, A, C));
            Assert.Null(ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                new[] { parent, missing }, A, D));
        }

        [Fact]
        public void Consolidation_eliminates_only_exact_reciprocal_balances()
        {
            Assert.True(ConsolidationService.AreReciprocalBalancesMatched(100m, -100m));
            Assert.True(ConsolidationService.AreReciprocalBalancesMatched(100m, -100.005m));
            Assert.False(ConsolidationService.AreReciprocalBalancesMatched(100m, -99m));
            Assert.False(ConsolidationService.AreReciprocalBalancesMatched(100m, 100m));
        }

        [Fact]
        public void Descendants_walks_down_the_tree()
        {
            AssertSameMembers(new[] { B, C }, GroupGraph.Descendants(Map(), A));
            AssertSameMembers(new[] { C }, GroupGraph.Descendants(Map(), B));
            Assert.Empty(GroupGraph.Descendants(Map(), C));
        }

        [Fact]
        public void Ancestors_walks_up_the_tree()
        {
            Assert.Equal(new[] { B, A }, GroupGraph.Ancestors(Map(), C));
            Assert.Empty(GroupGraph.Ancestors(Map(), A));
        }

        [Fact]
        public void A_circular_structure_does_not_hang()
        {
            var cyclic = new Dictionary<Guid, Guid?> { [A] = B, [B] = A };
            Assert.Equal(new[] { B }, GroupGraph.Ancestors(cyclic, A));
            Assert.Contains(B, GroupGraph.Descendants(cyclic, A));
        }

        [Fact]
        public void Visible_is_self_parents_and_subsidiaries_but_never_strangers()
        {
            AssertSameMembers(new[] { A, B, C }, GroupGraph.Visible(Map(), B));
            AssertSameMembers(new[] { D }, GroupGraph.Visible(Map(), D));
            Assert.DoesNotContain(D, GroupGraph.Visible(Map(), A));
        }

        [Fact]
        public void Ancestors_stop_at_a_parent_outside_the_tenant_scoped_map()
        {
            var outsideTenantParent = Guid.NewGuid();
            var scopedMap = new Dictionary<Guid, Guid?>
            {
                [A] = outsideTenantParent,
                [B] = null
            };

            Assert.Empty(GroupGraph.Ancestors(scopedMap, A));
            Assert.Equal(new[] { A }, GroupGraph.Visible(scopedMap, A));
        }

        [Fact]
        public void Cycle_detection()
        {
            Assert.True(GroupGraph.WouldCreateCycle(Map(), A, C));   // making A a child of its own grandchild
            Assert.True(GroupGraph.WouldCreateCycle(Map(), A, A));
            Assert.False(GroupGraph.WouldCreateCycle(Map(), C, A));
            Assert.False(GroupGraph.WouldCreateCycle(Map(), D, A));
        }

        // ---- the cross-tenant hole: re-parenting someone else's company, or attaching to a stranger ----

        [Fact]
        public void A_caller_cannot_change_another_tenants_company()
        {
            // D is a stranger to A: previously any signed-in user could re-parent it under themselves and then read its books.
            var error = GroupGraph.ValidateStructureChange(Map(), caller: A, target: D, newParent: A, () => true);
            Assert.NotNull(error);
        }

        [Fact]
        public void A_missing_company_is_reported_as_not_found()
        {
            Assert.Equal("Company not found.", GroupGraph.ValidateStructureChange(Map(), A, Guid.NewGuid(), null, () => true));
        }

        [Fact]
        public void A_parent_may_reorganise_its_own_subsidiaries()
        {
            Assert.Null(GroupGraph.ValidateStructureChange(Map(), A, C, A, () => false));      // move C directly under A
            Assert.Null(GroupGraph.ValidateStructureChange(Map(), A, C, null, () => false));   // detach C
        }

        [Fact]
        public void A_subsidiary_cannot_be_moved_under_an_outside_company()
        {
            Assert.NotNull(GroupGraph.ValidateStructureChange(Map(), A, C, D, () => true));
        }

        [Fact]
        public void A_company_cannot_attach_itself_to_a_parent_that_has_not_agreed()
        {
            // D tries to place itself under A, but A never registered D as a linked customer/supplier.
            var error = GroupGraph.ValidateStructureChange(Map(), caller: D, target: D, newParent: A, parentHasLinkedRecord: () => false);
            Assert.NotNull(error);
            Assert.Contains("linked", error);
        }

        [Fact]
        public void A_company_may_attach_itself_to_a_parent_that_registered_it()
        {
            Assert.Null(GroupGraph.ValidateStructureChange(Map(), D, D, A, () => true));
        }

        [Fact]
        public void Keeping_the_same_parent_needs_no_new_consent()
        {
            // B already sits under A; updating B's own record (e.g. ownership %) while keeping A needs no link record.
            Assert.Null(GroupGraph.ValidateStructureChange(Map(), B, B, A, () => false));
        }

        [Fact]
        public void A_change_that_would_create_a_cycle_is_refused()
        {
            var error = GroupGraph.ValidateStructureChange(Map(), A, A, C, () => true);
            Assert.NotNull(error);
            Assert.Contains("circular", error);
        }

        [Fact]
        public void An_unknown_parent_is_refused()
        {
            Assert.NotNull(GroupGraph.ValidateStructureChange(Map(), D, D, Guid.NewGuid(), () => true));
        }
    }


    public sealed class GroupStructureConcurrencyAcceptanceTests
    {
        [PostgresFact]
        public async Task Concurrent_mutually_linked_group_moves_cannot_create_a_cycle()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId, Name = "Concurrent group tenant", IsActive = true
                });
                seed.Companies.AddRange(
                    new Company { Id = companyA, TenantId = tenantId, Name = "Group company A", IsActive = true },
                    new Company { Id = companyB, TenantId = tenantId, Name = "Group company B", IsActive = true });
                seed.Customers.AddRange(
                    new Customer { CompanyId = companyA, Code = "LINK-B", Name = "Company B", LinkedCompanyId = companyB, IsActive = true },
                    new Customer { CompanyId = companyB, Code = "LINK-A", Name = "Company A", LinkedCompanyId = companyA, IsActive = true });
                await seed.SaveChangesAsync();
            }

            async Task<IActionResult> MoveAsync(Guid caller, Guid parent)
            {
                var actor = Guid.NewGuid();
                await using var context = db.NewContext(caller, actor, tenantId);
                var controller = new GroupController(context, null!, null!, null!, null!, null!, null!,
                    new GroupScopeService(context), new AuditService(context));
                controller.ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("company_id", caller.ToString()),
                            new Claim("tenant_id", tenantId.ToString()),
                            new Claim("sub", actor.ToString()),
                            new Claim(ClaimTypes.Role, "Administrator")
                        }, "group-concurrency-acceptance"))
                    }
                };
                return await controller.UpdateGroupStructure(caller,
                    new UpdateGroupStructureRequest(parent, 100m));
            }

            var outcomes = await Task.WhenAll(
                MoveAsync(companyA, companyB),
                MoveAsync(companyB, companyA));

            Assert.Single(outcomes.OfType<OkObjectResult>());
            Assert.Single(outcomes.OfType<BadRequestObjectResult>());

            await using var verify = db.NewContext(null);
            var graph = await verify.Companies.IgnoreQueryFilters()
                .Where(x => x.TenantId == tenantId)
                .ToDictionaryAsync(x => x.Id, x => x.ParentCompanyId);
            Assert.False(GroupGraph.WouldCreateCycle(graph, companyA, companyB) &&
                GroupGraph.WouldCreateCycle(graph, companyB, companyA));
            Assert.Single(await verify.AuditLogs.IgnoreQueryFilters()
                .Where(x => x.Action == "Group.StructureChanged").ToListAsync());
        }
    }

}
