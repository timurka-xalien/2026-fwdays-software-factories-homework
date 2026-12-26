using System.Net;
using System.Text.Json;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;

namespace Factory.Api;

// The factory's HTTP API. It has no login until the factory runs in Docker, so it serves only this computer.
internal static class TaskApi
{
    private static readonly JsonSerializerOptions Json = ProjectSettingsFile.Json;

    private sealed record NewTask(Guid ProjectId, string? Text = null, TaskKind Kind = TaskKind.Code,
        Guid? HoldoutTaskId = null);
    private sealed record NewAnswer(Guid QuestionId, TaskAnswer Answer, string? Comment = null);

    public static void Map(WebApplication app, string dataDirectory)
    {
        var api = app.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            var caller = context.HttpContext.Connection.RemoteIpAddress;
            if (caller == null || !IPAddress.IsLoopback(caller))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            // A web page open in a browser cannot send this type here without permission, so it cannot act for you.
            if (HttpMethods.IsPost(request.Method) && !request.HasJsonContentType())
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            return await next(context);
        });

        api.MapPost("/projects", async (HttpRequest request, IProjectRegistry projects, CancellationToken token) =>
            await HandleAsync(async () =>
            {
                var file = await ReadAsync<ProjectSettingsFile>(request, token);
                var project = await projects.RegisterAsync(file.Name, file.ToSettings(), token);
                return Results.Json(new { project.ProjectId, project.VersionId }, Json,
                    statusCode: StatusCodes.Status201Created);
            }));

        api.MapPost("/tasks", async (HttpRequest request, IFactoryTasks tasks, CancellationToken token) =>
            await HandleAsync(async () =>
            {
                var task = await ReadAsync<NewTask>(request, token);
                var id = await tasks.CreateAsync(task.ProjectId, task.Kind, task.Text ?? "", dataDirectory, token,
                    task.HoldoutTaskId);
                return Results.Json(new { taskId = id }, Json, statusCode: StatusCodes.Status201Created);
            }));

        api.MapGet("/tasks", async (IFactoryTasks tasks, CancellationToken token) =>
            Results.Json(await tasks.ListAsync(token), Json));

        api.MapGet("/tasks/{taskId:guid}", async (Guid taskId, IFactoryTasks tasks, CancellationToken token) =>
            await tasks.GetAsync(taskId, token) is { } task ? Results.Json(task, Json) : Results.NotFound());

        api.MapPost("/tasks/{taskId:guid}/answers",
            async (Guid taskId, HttpRequest request, IFactoryTasks tasks, CancellationToken token) =>
                await HandleAsync(async () =>
                {
                    var answer = await ReadAsync<NewAnswer>(request, token);
                    var result = await tasks.AnswerAsync(taskId, answer.QuestionId, answer.Answer, answer.Comment,
                        token);
                    return Results.Json(new { result }, Json, statusCode: result switch
                    {
                        AnswerResult.Applied => StatusCodes.Status200OK,
                        AnswerResult.QuestionNotFound => StatusCodes.Status404NotFound,
                        _ => StatusCodes.Status409Conflict
                    });
                }));

        api.MapPost("/tasks/{taskId:guid}/cancel",
            async (Guid taskId, IFactoryTasks tasks, CancellationToken token) =>
                await tasks.CancelAsync(taskId, token) ? Results.Ok() : Results.Conflict());
    }

    private static async Task<T> ReadAsync<T>(HttpRequest request, CancellationToken token) =>
        await JsonSerializer.DeserializeAsync<T>(request.Body, Json, token)
            ?? throw new ArgumentException("The request is empty.");

    private static async Task<IResult> HandleAsync(Func<Task<IResult>> handle)
    {
        try
        {
            return await handle();
        }
        catch (KeyNotFoundException error)
        {
            return Results.Json(new { error = error.Message }, Json, statusCode: StatusCodes.Status404NotFound);
        }
        catch (Exception error) when (error is ArgumentException or JsonException)
        {
            return Results.Json(new { error = error.Message }, Json, statusCode: StatusCodes.Status400BadRequest);
        }
    }
}
