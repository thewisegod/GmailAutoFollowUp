# Gmail Auto Follow-Up (.NET 9 Worker Service)

## Quick Start

1. **Add Google Cloud Credentials**
   - Go to Google Cloud Console, enable the **Gmail API**, publish your OAuth Consent Screen to **Production**, and download your Desktop App OAuth client JSON.
   - Rename the file to `credentials.json` and place it inside this `GmailAutoFollowUp` folder (next to `Program.cs`).

2. **Configure `appsettings.json`**
   - Update `MyEmailAddress` with your Gmail address.
   - `ResendAfter` is currently set to `"00:05:00"` (5 minutes) and `CheckInterval` to `"00:01:00"` (1 minute) for testing.
   - For production, change `ResendAfter` to `"24.00:00:00"` (24 days) and `CheckInterval` to `"12:00:00"` (12 hours), and populate `TargetLabels` with your college label names.

3. **Run the Application**
   ```bash
   dotnet restore
   dotnet run
   ```
   - On the first run, a browser window will open to authorize your Gmail account and save a refresh token locally in `token_store`.
