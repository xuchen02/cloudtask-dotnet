using System.Net;
using System.Text.Json;

using CloudTask.IntegrationTests.Infrastructure;

using Microsoft.EntityFrameworkCore;

namespace CloudTask.IntegrationTests.Tasks;

/// <summary>
/// Filters and sorting of <c>GET /tasks</c> against one fixed data set:
/// <code>
/// title                  project  status      priority  due         assignee
/// Fix login bug          Website  InProgress  Critical  2027-01-10  max   (description "Users cannot sign in")
/// Write API docs         Website  Todo        Low       2027-02-01  —
/// Design landing page    Website  InReview    High      —           ada   (description "100% responsive")
/// Update dependencies    Website  Todo        Medium    2027-01-20  max
/// Plan_sprint            Website  Done        High      2027-01-15  —
/// Mobile: login screen   Mobile   Todo        Medium    —           —
/// </code>
/// </summary>
[Collection(DatabaseTestGroup.Name)]
public sealed class TaskListTests(PostgresDatabaseFixture database) : IAsyncLifetime
{
    private CloudTaskApiFactory _factory = null!;
    private HttpClient _http = null!;
    private ApiTestClient _api = null!;

    private Guid _acme;
    private string _max = null!;
    private Guid _website;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Org => $"/api/v1/organizations/{_acme}";

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new CloudTaskApiFactory(database.ConnectionString);
        _http = _factory.CreateClient();
        _api = new ApiTestClient(_http);

        string owner;
        (_acme, owner) = await _api.CreateOrganizationAsync("ana@example.com", "acme");
        _max = await _api.JoinAsync(_acme, owner, "max@example.com", "Member");
        await _api.JoinAsync(_acme, owner, "ada@example.com", "Admin");
        var maxId = await UserIdAsync("max@example.com");
        var adaId = await UserIdAsync("ada@example.com");

        _website = await CreateProjectAsync("Website");
        var mobile = await CreateProjectAsync("Mobile");

        await SeedAsync(_website, "Fix login bug", "Users cannot sign in", "Critical", "2027-01-10", maxId, "InProgress");
        await SeedAsync(_website, "Write API docs", null, "Low", "2027-02-01", null);
        await SeedAsync(_website, "Design landing page", "100% responsive", "High", null, adaId, "InProgress", "InReview");
        await SeedAsync(_website, "Update dependencies", null, "Medium", "2027-01-20", maxId);
        await SeedAsync(_website, "Plan_sprint", null, "High", "2027-01-15", null, "InProgress", "InReview", "Done");
        await SeedAsync(mobile, "Mobile: login screen", null, "Medium", null, null);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData("status=Todo", "Mobile: login screen,Update dependencies,Write API docs")]
    [InlineData("status=Todo&status=InProgress", "Fix login bug,Mobile: login screen,Update dependencies,Write API docs")]
    [InlineData("priority=High&priority=Critical", "Design landing page,Fix login bug,Plan_sprint")]
    [InlineData("assigneeId=me", "Fix login bug,Update dependencies")]
    [InlineData("assigneeId=none", "Mobile: login screen,Plan_sprint,Write API docs")]
    [InlineData("dueFrom=2027-01-12&dueTo=2027-01-31", "Plan_sprint,Update dependencies")]
    [InlineData("dueFrom=2027-01-20", "Update dependencies,Write API docs")]
    [InlineData("search=LOGIN", "Fix login bug,Mobile: login screen")]
    [InlineData("search=sign%20in", "Fix login bug")] // matches the description
    [InlineData("search=100%25", "Design landing page")] // "100%": the % is literal, not a wildcard
    [InlineData("search=_", "Plan_sprint")] // "_" is literal, not "any character"
    [InlineData("status=Todo&assigneeId=me&search=update", "Update dependencies")]
    public async Task Filters_ReturnExactlyTheMatchingTasks(string filter, string expected)
    {
        var page = await ListAsync($"?{filter}&pageSize=100");

        Assert.Equal(expected.Split(','), Titles(page).Order(StringComparer.Ordinal));
        Assert.Equal(expected.Split(',').Length, page.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task AssigneeFilter_AcceptsAUserId()
    {
        var ada = await UserIdAsync("ada@example.com");

        Assert.Equal(["Design landing page"], Titles(await ListAsync($"?assigneeId={ada}")));
    }

    [Theory]
    [InlineData("-priority,title", "Fix login bug,Design landing page,Plan_sprint,Mobile: login screen,Update dependencies,Write API docs")]
    [InlineData("dueDate", "Fix login bug,Plan_sprint,Update dependencies,Write API docs,Design landing page,Mobile: login screen")]
    [InlineData("-dueDate", "Write API docs,Update dependencies,Plan_sprint,Fix login bug,Design landing page,Mobile: login screen")]
    [InlineData("status,title", "Mobile: login screen,Update dependencies,Write API docs,Fix login bug,Design landing page,Plan_sprint")]
    [InlineData("createdAt", "Fix login bug,Write API docs,Design landing page,Update dependencies,Plan_sprint,Mobile: login screen")]
    [InlineData("", "Mobile: login screen,Plan_sprint,Update dependencies,Design landing page,Write API docs,Fix login bug")] // default: newest first
    public async Task Sort_OrdersByTheRequestedKeys(string sort, string expected)
    {
        var page = await ListAsync($"?sort={sort}");

        Assert.Equal(expected.Split(','), Titles(page));
    }

    [Fact]
    public async Task SortedPages_DoNotRepeatOrSkipTasks()
    {
        var seen = new List<string>();
        for (var page = 1; page <= 3; page++)
        {
            seen.AddRange(Titles(await ListAsync($"?sort=-priority&pageSize=2&page={page}"))); // priorities tie: id decides
        }

        Assert.Equal(6, seen.Distinct().Count());
    }

    [Theory]
    [InlineData("status=Bogus")]
    [InlineData("priority=Urgent")]
    [InlineData("assigneeId=bob")]
    [InlineData("dueFrom=2027-02-01&dueTo=2027-01-01")]
    [InlineData("dueFrom=not-a-date")]
    [InlineData("sort=assignee")]
    [InlineData("sort=title,-title")]
    [InlineData("sort=-")]
    [InlineData("pageSize=101")]
    public async Task InvalidQueries_Return400(string query)
    {
        await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Org}/tasks?{query}", _max);
    }

    [Fact]
    public async Task TooLongSearch_Returns400WithAFieldError()
    {
        var problem = await _api.ExpectAsync(HttpStatusCode.BadRequest, HttpMethod.Get, $"{Org}/tasks?search={new string('a', 101)}", _max);

        Assert.True(problem.GetProperty("errors").TryGetProperty("search", out _));
    }

    private Task<JsonElement> ListAsync(string query) =>
        _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Org}/tasks{query}", _max);

    private static List<string> Titles(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("title").GetString()!).ToList();

    private async Task<Guid> CreateProjectAsync(string name) =>
        (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects", _max, new { name })).GetProperty("id").GetGuid();

    private async Task SeedAsync(
        Guid project, string title, string? description, string priority, string? dueDate, Guid? assignee, params string[] statuses)
    {
        var task = (await _api.ExpectAsync(HttpStatusCode.Created, HttpMethod.Post, $"{Org}/projects/{project}/tasks", _max,
            new { title, description, priority, dueDate })).GetProperty("id").GetGuid();

        if (assignee is not null)
        {
            await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Put, $"{Org}/tasks/{task}/assignee", _max, new { userId = assignee });
        }

        foreach (var status in statuses)
        {
            await _api.ExpectAsync(HttpStatusCode.OK, HttpMethod.Patch, $"{Org}/tasks/{task}", _max, new { status });
        }
    }

    private async Task<Guid> UserIdAsync(string email)
    {
        await using var db = database.CreateDbContext();
        return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct);
    }
}