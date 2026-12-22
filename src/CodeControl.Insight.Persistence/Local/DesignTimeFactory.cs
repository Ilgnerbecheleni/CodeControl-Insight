using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CodeControl.Insight.Persistence.Local;

/// <summary>Usado somente pelo comando <c>dotnet ef</c> ao gerar migrações.</summary>
internal sealed class DesignTimeFactory : IDesignTimeDbContextFactory<InsightDbContext>
{
    public InsightDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<InsightDbContext>().UseSqlite("Data Source=design.db").Options);
}
