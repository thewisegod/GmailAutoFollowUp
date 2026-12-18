using GmailAutoFollowUp;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<GmailFollowUpOptions>(
    builder.Configuration.GetSection(GmailFollowUpOptions.SectionName));

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
