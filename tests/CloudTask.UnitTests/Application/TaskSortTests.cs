using CloudTask.Application.Tasks;
using CloudTask.Domain.Projects;
using CloudTask.Domain.Tasks;

namespace CloudTask.UnitTests.Application;

public sealed class TaskSortTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, "createdAt:desc")]
    [InlineData("", "createdAt:desc")]
    [InlineData("dueDate,-priority", "dueDate:asc priority:desc")]
    [InlineData(" -Title , status ", "title:desc status:asc")]
    public void TryParse_AcceptsKnownFields(string? sort, string expected)
    {
        Assert.True(TaskSort.TryParse(sort, out var keys));
        Assert.Equal(expected, string.Join(' ', keys.Select(k => $"{k.Field}:{(k.Descending ? "desc" : "asc")}")));
    }

    [Theory]
    [InlineData("assignee")]
    [InlineData("title,-title")]
    [InlineData("-")]
    [InlineData("title,")]
    [InlineData("id")] // the tie-breaker is internal, not a client choice
    public void TryParse_RejectsUnknownOrRepeatedFields(string sort)
    {
        Assert.False(TaskSort.TryParse(sort, out _));
    }

    [Fact]
    public void Ties_AreBrokenById_WhateverOrderTheSourceHasThem()
    {
        var project = Project.Create(Guid.NewGuid(), "Website", null, Guid.NewGuid(), Now);
        var tasks = Enumerable.Range(1, 5)
            .Select(i => TaskItem.Create(project, $"Task {i}", null, TaskPriority.Medium, null, Guid.NewGuid(), Now))
            .ToList();

        // LINQ to Objects sorts stably, so without the id key the result would keep this reverse order.
        var source = tasks.OrderByDescending(t => t.Id).AsQueryable();
        Assert.True(TaskSort.TryParse("priority", out var keys));

        var sorted = TaskSort.Apply(source, keys).Select(t => t.Id);

        Assert.Equal(tasks.Select(t => t.Id).Order(), sorted);
    }
}