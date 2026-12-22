using System.Text.Json;

record Character(string Id, string Version, string Name, string Alias);

record Fixture(string World, Character[] Characters, string Scene, string[] Responses, string Expected)
{
    public static Fixture Load() => JsonSerializer.Deserialize<Fixture>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sample.json")), JsonSerializerOptions.Web)!;

    public IEnumerable<Character> Find(string query) =>
        Characters.Where(c => c.Name.Contains(query) || c.Alias.Contains(query));
}

sealed class FakeModel(IEnumerable<string> responses)
{
    readonly Queue<string> replies = new(responses);
    public Task<string> ReplyAsync(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult(replies.Dequeue());
    }
}
