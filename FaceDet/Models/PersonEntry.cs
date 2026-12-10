namespace FaceDet;

public sealed record PersonEntry(long Id, string Name, float[] Vector, int SampleCount, string? AvatarPath = null);
