using System.Text.Json;
using System.Text.Json.Serialization;

using CloudTask.Application.Common;
using CloudTask.Application.Tasks;
using CloudTask.Domain.Tasks;

namespace CloudTask.UnitTests.Application;

public sealed class PatchFieldTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static UpdateTaskRequest Parse(string json) => JsonSerializer.Deserialize<UpdateTaskRequest>(json, Web)!;

    [Fact]
    public void AbsentFields_AreNotSet()
    {
        var request = Parse("{}");

        Assert.False(request.Title.IsSet);
        Assert.False(request.DueDate.IsSet);
        Assert.False(request.Status.IsSet);
        Assert.False(request.ChangesDetails);
    }

    [Fact]
    public void ExplicitNull_IsSet_WithANullValue()
    {
        var request = Parse("""{ "dueDate": null, "description": null }""");

        Assert.True(request.DueDate.IsSet);
        Assert.Null(request.DueDate.Value);
        Assert.True(request.Description.IsSet);
        Assert.Null(request.Description.Value);
        Assert.False(request.Title.IsSet);
    }

    [Fact]
    public void Values_AreRead_IncludingEnumsAsStringsAndDates()
    {
        var request = Parse("""{ "title": "Ship it", "priority": "High", "dueDate": "2027-01-15", "status": "InProgress" }""");

        Assert.Equal("Ship it", request.Title.Value);
        Assert.Equal(TaskPriority.High, request.Priority.Value);
        Assert.Equal(new DateOnly(2027, 1, 15), request.DueDate.Value);
        Assert.Equal(TaskItemStatus.InProgress, request.Status.Value);
    }

    [Fact]
    public void GetValueOr_KeepsTheCurrentValue_WhenNotSet()
    {
        Assert.Equal("current", default(PatchField<string>).GetValueOr("current"));
        Assert.Equal("new", new PatchField<string>("new").GetValueOr("current"));
        Assert.Null(new PatchField<string?>(null).GetValueOr("current"));
    }

    [Fact]
    public void UnknownEnumName_IsRejected()
    {
        Assert.ThrowsAny<JsonException>(() => Parse("""{ "priority": "Urgent" }"""));
    }
}