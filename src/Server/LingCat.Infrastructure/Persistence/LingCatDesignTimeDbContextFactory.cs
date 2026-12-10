using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LingCat.Infrastructure.Persistence;

internal sealed class LingCatDesignTimeDbContextFactory : IDesignTimeDbContextFactory<LingCatDbContext>
{
    public LingCatDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<LingCatDbContext>()
            .UseSqlite("Data Source=lingcat.design.db")
            .Options;

        return new LingCatDbContext(options);
    }
}
