using FeatureFlags.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FeatureFlags.Tests.Integration;

[Collection("api")]
public class MigrationTests(ApiFixture api)
{
    // Catches a model change that was committed without its migration.
    [Fact]
    public void The_model_has_no_changes_without_a_migration()
    {
        using var scope = api.Services.CreateScope();
        Assert.False(scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.HasPendingModelChanges());
    }
}
