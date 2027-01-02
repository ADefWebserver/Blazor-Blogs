IF OBJECT_ID(N'dbo.McpAccessTokens', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[McpAccessTokens] (
        [TokenId] uniqueidentifier NOT NULL
            CONSTRAINT [PK_McpAccessTokens] PRIMARY KEY,
        [UserId] nvarchar(450) NOT NULL
            CONSTRAINT [FK_McpAccessTokens_Users]
            REFERENCES [dbo].[AspNetUsers]([Id]) ON DELETE CASCADE,
        [Name] nvarchar(100) NOT NULL,
        [TokenHash] char(64) NOT NULL
            CONSTRAINT [UQ_McpAccessTokens_Hash] UNIQUE,
        [Prefix] nvarchar(16) NOT NULL,
        [Access] nvarchar(10) NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [ExpiresUtc] datetime2 NOT NULL,
        [LastUsedUtc] datetime2 NULL,
        [RevokedUtc] datetime2 NULL
    )
END

-- Requests and uploads hold copies of the token name and the user, without a
-- foreign key, because a row outlives both
IF OBJECT_ID(N'dbo.McpRequests', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[McpRequests] (
        [RequestId] uniqueidentifier NOT NULL
            CONSTRAINT [PK_McpRequests] PRIMARY KEY,
        [TokenId] uniqueidentifier NOT NULL,
        [TokenName] nvarchar(100) NOT NULL,
        [RequestedByUserId] nvarchar(450) NOT NULL,
        [RequestedBy] nvarchar(256) NOT NULL,
        [Action] nvarchar(60) NOT NULL,
        [ArgumentsJson] nvarchar(max) NOT NULL,
        [ArgumentsHash] char(64) NOT NULL,
        [TargetId] nvarchar(450) NULL,
        [Summary] nvarchar(500) NOT NULL,
        [PreviewJson] nvarchar(max) NOT NULL,
        [StateHash] char(64) NOT NULL,
        [Reason] nvarchar(500) NOT NULL,
        [Status] nvarchar(12) NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [ExpiresUtc] datetime2 NOT NULL,
        [DecidedBy] nvarchar(256) NULL,
        [DecidedUtc] datetime2 NULL,
        [FinishedUtc] datetime2 NULL,
        [ProgressJson] nvarchar(max) NULL,
        [ResultJson] nvarchar(max) NULL,
        [Error] nvarchar(1000) NULL
    )
    CREATE INDEX [IX_McpRequests_Status]
        ON [dbo].[McpRequests]([Status], [CreatedUtc])
END

IF OBJECT_ID(N'dbo.McpUploads', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[McpUploads] (
        [UploadId] uniqueidentifier NOT NULL
            CONSTRAINT [PK_McpUploads] PRIMARY KEY,
        [TokenId] uniqueidentifier NOT NULL,
        [TokenName] nvarchar(100) NOT NULL,
        [RequestedByUserId] nvarchar(450) NOT NULL,
        [RequestedBy] nvarchar(256) NOT NULL,
        [Kind] nvarchar(10) NOT NULL,
        [DetailsJson] nvarchar(max) NOT NULL,
        [Status] nvarchar(12) NOT NULL,
        [CreatedUtc] datetime2 NOT NULL,
        [ExpiresUtc] datetime2 NOT NULL,
        [StartedUtc] datetime2 NULL,
        [FinishedUtc] datetime2 NULL,
        [ResultJson] nvarchar(max) NULL,
        [Error] nvarchar(1000) NULL
    )
END

IF OBJECT_ID(N'dbo.McpAuditLog', N'U') IS NULL
BEGIN
    CREATE TABLE [dbo].[McpAuditLog] (
        [AuditId] bigint IDENTITY(1,1) NOT NULL
            CONSTRAINT [PK_McpAuditLog] PRIMARY KEY,
        [CreatedUtc] datetime2 NOT NULL,
        [TokenId] uniqueidentifier NULL,
        [TokenName] nvarchar(100) NULL,
        [UserName] nvarchar(256) NOT NULL,
        [Tool] nvarchar(60) NOT NULL,
        [TargetId] nvarchar(450) NULL,
        [ReferenceId] uniqueidentifier NULL,
        [Outcome] nvarchar(30) NOT NULL,
        [Summary] nvarchar(1000) NOT NULL,
        [BeforeJson] nvarchar(max) NULL,
        [DurationMs] int NOT NULL,
        [IpAddress] nvarchar(64) NULL
    )
    CREATE INDEX [IX_McpAuditLog_CreatedUtc]
        ON [dbo].[McpAuditLog]([CreatedUtc])
END

IF NOT EXISTS (
    SELECT 1 FROM [dbo].[Settings]
    WHERE [SettingName] = N'McpEnabled')
    INSERT INTO [dbo].[Settings] ([SettingName], [SettingValue])
    VALUES (N'McpEnabled', N'False')

UPDATE [dbo].[Settings]
SET [SettingValue] = '10.09.00'
WHERE [SettingName] = 'VersionNumber'
