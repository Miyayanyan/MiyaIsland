namespace MiyaIsland.Models;

public sealed class PetState
{
    public string Name { get; set; } = "米娅兔兔";
    public int Affection { get; set; }
    public int Energy { get; set; } = 100;
    public int InteractionCount { get; set; }
    public int DanceSeconds { get; set; }
    public DateTime LastInteractionUtc { get; set; } = DateTime.UtcNow;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool IsVisible { get; set; }

    public string Personality => Affection switch
    {
        < 5 => "有点害羞",
        < 15 => "开始亲近",
        < 30 => "活泼黏人",
        _ => "最喜欢你"
    };
}
