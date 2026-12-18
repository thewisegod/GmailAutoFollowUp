namespace GmailAutoFollowUp;

public class GmailFollowUpOptions
{
    public const string SectionName = "GmailFollowUp";

    public string MyEmailAddress { get; set; } = string.Empty;
    public string CredentialsPath { get; set; } = "credentials.json";
    public string TokenStorePath { get; set; } = "token_store";
    public TimeSpan ResendAfter { get; set; } = TimeSpan.FromDays(24);
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(12);
    public List<string> TargetLabels { get; set; } = new();
}
