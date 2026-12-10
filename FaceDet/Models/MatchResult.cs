namespace FaceDet;

public sealed record MatchResult(FaceBox Box, PersonEntry Person, float Score);
