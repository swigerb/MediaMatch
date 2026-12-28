using System.Net;
using System.Text.Json;
using FluentAssertions;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Providers;

namespace MediaMatch.Infrastructure.Tests.Providers;

public sealed class LlmProviderTests
{
    private const string ChatAnswer = """{"choices":[{"message":{"role":"assistant","content":"{\"candidates\":[]}"}}]}""";
    private const string OllamaAnswer = """{"message":{"role":"assistant","content":"{\"candidates\":[]}"},"done":true}""";

    private static readonly LlmQuestion Question =
        new("Identify the file.", "Movie \"Ü\".mkv", """{"type":"object","properties":{}}""");

    private static LlmConfiguration Configuration => new()
    {
        OpenAiApiKey = " sk-test ",
        AzureOpenAiEndpoint = "https://example.openai.azure.com/openai/deployments/old",
        AzureOpenAiApiKey = "azure-key",
        AzureOpenAiDeployment = "my-deployment"
    };

    [Fact]
    public async Task AskAsync_OpenAi_SendsKeyModelAndSchemaOnlyToOpenAi()
    {
        var handler = new RecordingHandler(ChatAnswer);

        var answer = await new OpenAiProvider(new HttpClient(handler)).AskAsync(Configuration, Question);

        answer.Should().Be("""{"candidates":[]}""");
        handler.Address.Should().Be("https://api.openai.com/v1/chat/completions");
        handler.Headers.Should().Contain("Authorization", "Bearer sk-test");
        var body = handler.Body;
        body.GetProperty("model").GetString().Should().Be("gpt-6-luna");
        body.GetProperty("store").GetBoolean().Should().BeFalse();
        body.GetProperty("messages")[0].GetProperty("content").GetString().Should().Be(Question.Instructions);
        body.GetProperty("messages")[1].GetProperty("content").GetString().Should().Be(Question.Text);
        body.GetProperty("response_format").GetProperty("json_schema").GetProperty("strict").GetBoolean()
            .Should().BeTrue();

        // Current models refuse a request that has either of these.
        body.TryGetProperty("max_tokens", out _).Should().BeFalse();
        body.TryGetProperty("temperature", out _).Should().BeFalse();
    }

    [Fact]
    public async Task AskAsync_AzureOpenAi_UsesTheResourcesV1Api()
    {
        var handler = new RecordingHandler(ChatAnswer);

        await new AzureOpenAiProvider(new HttpClient(handler)).AskAsync(Configuration, Question);

        handler.Address.Should().Be("https://example.openai.azure.com/openai/v1/chat/completions");
        handler.Headers.Should().Contain("api-key", "azure-key").And.NotContainKey("Authorization");
        handler.Body.GetProperty("model").GetString().Should().Be("my-deployment");
    }

    [Fact]
    public async Task AskAsync_Ollama_SendsNoKey()
    {
        var handler = new RecordingHandler(OllamaAnswer);

        var answer = await new OllamaProvider(new HttpClient(handler)).AskAsync(Configuration, Question);

        answer.Should().Be("""{"candidates":[]}""");
        handler.Address.Should().Be("http://localhost:11434/api/chat");
        handler.Headers.Should().NotContainKeys("Authorization", "api-key");
        handler.Body.GetProperty("model").GetString().Should().Be("gemma4:e2b");
        handler.Body.GetProperty("stream").GetBoolean().Should().BeFalse();
        handler.Body.GetProperty("format").GetProperty("type").GetString().Should().Be("object");
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, LlmProblem.KeyRefused)]
    [InlineData(HttpStatusCode.TooManyRequests, LlmProblem.LimitReached)]
    [InlineData(HttpStatusCode.NotFound, LlmProblem.ModelNotFound)]
    [InlineData(HttpStatusCode.BadRequest, LlmProblem.RequestRefused)]
    [InlineData(HttpStatusCode.TemporaryRedirect, LlmProblem.RequestRefused)]
    [InlineData(HttpStatusCode.ServiceUnavailable, LlmProblem.ServerError)]
    public async Task AskAsync_ErrorStatus_SaysWhatIsWrongWithoutQuotingTheAnswer(
        HttpStatusCode status, LlmProblem problem)
    {
        var handler = new RecordingHandler("secret answer", status);

        var failure = await new OpenAiProvider(new HttpClient(handler))
            .Invoking(provider => provider.AskAsync(Configuration, Question))
            .Should().ThrowAsync<LlmServiceException>();

        failure.Which.Problem.Should().Be(problem);
        failure.Which.StatusCode.Should().Be((int)status);
        failure.Which.ToString().Should().NotContain("secret answer").And.NotContain("sk-test");
        handler.Requests.Should().Be(1, "a repeated request could cost the user money");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"message":{"content":null,"refusal":"No."}}]}""")]
    [InlineData("""{"choices":[{"message":{"content":""}}]}""")]
    [InlineData("""{"choices":[{"message":{"content":["text"]}}]}""")]
    public async Task AskAsync_AnswerWithoutText_IsUnusable(string answer)
    {
        var failure = await new OpenAiProvider(new HttpClient(new RecordingHandler(answer)))
            .Invoking(provider => provider.AskAsync(Configuration, Question))
            .Should().ThrowAsync<LlmServiceException>();

        failure.Which.Problem.Should().Be(LlmProblem.UnusableAnswer);
    }

    [Fact]
    public async Task AskAsync_NoConnection_IsUnreachable()
    {
        var handler = new RecordingHandler(ChatAnswer) { Failure = new HttpRequestException("refused") };

        var failure = await new OllamaProvider(new HttpClient(handler))
            .Invoking(provider => provider.AskAsync(Configuration, Question))
            .Should().ThrowAsync<LlmServiceException>();

        failure.Which.Problem.Should().Be(LlmProblem.Unreachable);
    }

    [Fact]
    public async Task AskAsync_UserCancels_IsNotReportedAsATimeout()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await new OpenAiProvider(new HttpClient(new RecordingHandler(ChatAnswer)))
            .Invoking(provider => provider.AskAsync(Configuration, Question, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    private sealed class RecordingHandler(string answer, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public string? Address { get; private set; }

        public Dictionary<string, string> Headers { get; private set; } = [];

        public JsonElement Body { get; private set; }

        public int Requests { get; private set; }

        public Exception? Failure { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests++;
            if (Failure is not null)
                throw Failure;
            Address = request.RequestUri!.AbsoluteUri;
            Headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value));
            Body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            return new HttpResponseMessage(status) { Content = new StringContent(answer) };
        }
    }
}
