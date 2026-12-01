using Backend.Data;
using Microsoft.AspNetCore.Mvc;

namespace Fixture.Modules
{
    public static class ArchFixtureMarker;
}

namespace Fixture.Modules.Crm.Opportunities.Domain
{
    public static class BadRule
    {
        public static void Use(AppDbContext db) => _ = db.ToString();
    }
}

namespace Fixture.Modules.Crm.Opportunities.Application
{
    public static class BadUseCase
    {
        public static void Use(HttpClient client) => _ = client.ToString();
    }
}

namespace Fixture.Modules.PageMessage.Application
{
    public static class BadPort
    {
        public static void Use(AppDbContext db) => _ = db.ToString();
    }
}

namespace Fixture.Modules.Alpha
{
    public sealed class BadController : ControllerBase
    {
        public BadController(AppDbContext db) => _ = db.ToString();
    }

    public static class UsesBeta
    {
        public static void Touch(Fixture.Modules.Beta.Marker marker) => _ = marker.ToString();
    }
}

namespace Fixture.Modules.Beta
{
    public sealed class Marker;
}
