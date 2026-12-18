using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using Microsoft.Extensions.Options;
using MimeKit;

namespace GmailAutoFollowUp;

public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IOptionsMonitor<GmailFollowUpOptions> _optionsMonitor;

    public Worker(
        ILogger<Worker> logger,
        IOptionsMonitor<GmailFollowUpOptions> optionsMonitor)
    {
        _logger = logger;
        _optionsMonitor = optionsMonitor;
    }

    //protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    //{
    //    _logger.LogInformation("Gmail Auto Follow-Up Service started.");

    //    while (!stoppingToken.IsCancellationRequested)
    //    {
    //        var options = _optionsMonitor.CurrentValue;

    //        try
    //        {
    //            await ProcessLabelsAsync(options, stoppingToken);
    //        }
    //        catch (Exception ex)
    //        {
    //            _logger.LogError(ex, "An error occurred while checking Gmail labels.");
    //        }

    //        _logger.LogInformation("Next check scheduled in {Interval}.", options.CheckInterval);
    //        await Task.Delay(options.CheckInterval, stoppingToken);
    //    }
    //}

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Gmail Auto Follow-Up Service started.");

        try
        {
            var options = _optionsMonitor.CurrentValue;

            var easternTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
                OperatingSystem.IsWindows()
                    ? "Eastern Standard Time"
                    : "America/New_York");

            var nowEastern = TimeZoneInfo.ConvertTime(
                DateTimeOffset.UtcNow,
                easternTimeZone);

            // Today at 8:10 PM Eastern
            var runTimeEastern = new DateTimeOffset(
                nowEastern.Year,
                nowEastern.Month,
                nowEastern.Day,
                20,
                12,
                0,
                nowEastern.Offset);

            if (nowEastern < runTimeEastern)
            {
                var delay = runTimeEastern - nowEastern;

                _logger.LogInformation(
                    "Waiting until {RunTime} Eastern Time.",
                    runTimeEastern);

                await Task.Delay(delay, stoppingToken);
            }
            else
            {
                _logger.LogInformation(
                    "8:10 PM Eastern has already passed. Running now.");
            }

            _logger.LogInformation("Processing labels...");
            await ProcessLabelsAsync(options, stoppingToken);

            _logger.LogInformation("Processing complete. Exiting.");
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Application cancelled.");
        }
    }


    private async Task<GmailService> CreateGmailServiceAsync(GmailFollowUpOptions options, CancellationToken ct)
    {
        using var stream = new FileStream(options.CredentialsPath, FileMode.Open, FileAccess.Read);
        var clientSecrets = await GoogleClientSecrets.FromStreamAsync(stream, ct);

        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            clientSecrets.Secrets,
            new[] { GmailService.Scope.GmailModify },
            "user",
            ct,
            new FileDataStore(options.TokenStorePath, true));

        return new GmailService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "Gmail Auto Follow-Up"
        });
    }

    private async Task ProcessLabelsAsync(GmailFollowUpOptions options, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.MyEmailAddress) || options.TargetLabels.Count == 0)
        {
            _logger.LogWarning("MyEmailAddress or TargetLabels is empty in appsettings.json.");
            return;
        }

        using var service = await CreateGmailServiceAsync(options, ct);

        await DumpLabelsAsJsonAsync(service, ct);

        var labelsResponse = await service.Users.Labels.List("me").ExecuteAsync(ct);
        var labelMap = labelsResponse.Labels
            .Where(l => !string.IsNullOrEmpty(l.Name) && !string.IsNullOrEmpty(l.Id))
            .ToDictionary(l => l.Name, l => l.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var labelName in options.TargetLabels)
        {
            if (ct.IsCancellationRequested) break;

            if (!labelMap.TryGetValue(labelName, out var labelId))
            {
                _logger.LogWarning("Label '{LabelName}' was not found in Gmail.", labelName);
                continue;
            }

            await ProcessSingleLabelAsync(service, options, labelName, labelId, ct);

            await Task.Delay(250, ct);
        }
    }

    private async Task ProcessSingleLabelAsync(
        GmailService service,
        GmailFollowUpOptions options,
        string labelName,
        string labelId,
        CancellationToken ct)
    {
        var listRequest = service.Users.Threads.List("me");
        listRequest.LabelIds = labelId;
        var threadsResponse = await listRequest.ExecuteAsync(ct);

        if (threadsResponse.Threads == null || threadsResponse.Threads.Count == 0)
        {
            _logger.LogDebug("No threads found under label '{LabelName}'.", labelName);
            return;
        }

        Message? latestMessage = null;
        DateTimeOffset latestDate = DateTimeOffset.MinValue;
        bool latestIsFromMe = false;

        foreach (var threadItem in threadsResponse.Threads)
        {
            var threadRequest = service.Users.Threads.Get("me", threadItem.Id);
            threadRequest.Format = UsersResource.ThreadsResource.GetRequest.FormatEnum.Metadata;
            threadRequest.MetadataHeaders = new[] { "From", "Subject", "To" };

            var thread = await threadRequest.ExecuteAsync(ct);
            if (thread.Messages == null) continue;

            foreach (var msg in thread.Messages)
            {
                // Skip drafts
                if (msg.LabelIds != null && msg.LabelIds.Contains("DRAFT")) continue;

                if (!msg.InternalDate.HasValue) continue;

                var msgDate = DateTimeOffset.FromUnixTimeMilliseconds(msg.InternalDate.Value);
                if (msgDate > latestDate)
                {
                    var fromHeader = msg.Payload?.Headers?
                        .FirstOrDefault(h => h.Name.Equals("From", StringComparison.OrdinalIgnoreCase))?.Value ?? "";

                    bool isFromMe = fromHeader.Contains(options.MyEmailAddress, StringComparison.OrdinalIgnoreCase);

                    latestDate = msgDate;
                    latestMessage = msg;
                    latestIsFromMe = isFromMe;
                }
            }
        }

        if (latestMessage == null)
        {
            _logger.LogDebug("No valid messages found under label '{LabelName}'.", labelName);
            return;
        }

        // Skip if the latest email in the chain is a response to you (not sent from you)
        if (!latestIsFromMe)
        {
            _logger.LogInformation(
                "Latest message under label '{LabelName}' is a response to you (not sent from you). Skipping.",
                labelName);
            return;
        }

        var elapsed = DateTimeOffset.UtcNow - latestDate;
        _logger.LogInformation(
            "Label '{LabelName}': Latest message was sent by you {Elapsed} ago (Threshold: {Threshold}).",
            labelName, elapsed.ToString(@"dd\.hh\:mm\:ss"), options.ResendAfter);

        if (elapsed >= options.ResendAfter)
        {
            await ResendAsNewEmailAsync(service, latestMessage.Id, labelId, labelName, ct);
        }
    }

    private async Task ResendAsNewEmailAsync(
        GmailService service,
        string originalMessageId,
        string labelId,
        string labelName,
        CancellationToken ct)
    {
        _logger.LogInformation("Resending email for label '{LabelName}' as a new standalone message...", labelName);

        var rawRequest = service.Users.Messages.Get("me", originalMessageId);
        rawRequest.Format = UsersResource.MessagesResource.GetRequest.FormatEnum.Raw;
        var originalRawMsg = await rawRequest.ExecuteAsync(ct);

        byte[] rawBytes = Base64UrlDecode(originalRawMsg.Raw);
        using var memoryStream = new MemoryStream(rawBytes);
        var mimeMessage = await MimeMessage.LoadAsync(memoryStream, ct);

        mimeMessage.Headers.Remove(HeaderId.MessageId);
        mimeMessage.Headers.Remove(HeaderId.InReplyTo);
        mimeMessage.Headers.Remove(HeaderId.References);
        mimeMessage.Headers.Remove("Thread-Topic");
        mimeMessage.Headers.Remove("Thread-Index");
        mimeMessage.Date = DateTimeOffset.Now;

        using var outStream = new MemoryStream();
        await mimeMessage.WriteToAsync(outStream, ct);
        var newGmailMessage = new Message
        {
            Raw = Base64UrlEncode(outStream.ToArray())
        };

        var sentMessage = await service.Users.Messages.Send(newGmailMessage, "me").ExecuteAsync(ct);

        var modifyRequest = new ModifyMessageRequest
        {
            AddLabelIds = new List<string> { labelId }
        };
        await service.Users.Messages.Modify(modifyRequest, "me", sentMessage.Id).ExecuteAsync(ct);

        _logger.LogInformation(
            "Successfully resent standalone email for '{LabelName}'. New Message ID: {NewId}",
            labelName, sentMessage.Id);
    }

    private static byte[] Base64UrlDecode(string input)
    {
        string base64 = input.Replace('-', '+').Replace('_', '/');
        switch (base64.Length % 4)
        {
            case 2: base64 += "=="; break;
            case 3: base64 += "="; break;
        }
        return Convert.FromBase64String(base64);
    }

    private static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private async Task DumpLabelsAsJsonAsync(GmailService service, CancellationToken ct)
    {
        var labelsResponse = await service.Users.Labels.List("me").ExecuteAsync(ct);

        var labels = labelsResponse.Labels
            .Where(l =>
                !string.IsNullOrWhiteSpace(l.Name) &&
                l.Type == "user")
            .Select(l => l.Name)
            .OrderBy(x => x)
            .ToList();

        var json = System.Text.Json.JsonSerializer.Serialize(
            new { TargetLabels = labels },
            new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true
            });

        Console.WriteLine(json);
    }
}
