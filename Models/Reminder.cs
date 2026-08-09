namespace MiyaIsland.Models;

public sealed class Reminder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public DateTime DueAt { get; set; }
    public bool Completed { get; set; }
    public bool Notified { get; set; }
}
