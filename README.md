# Blazor-Blogs
#### Simple blogging application written in Microsoft Server Side Blazor

[![Deploy to Azure](https://aka.ms/deploytoazurebutton)](https://portal.azure.com/#create/Microsoft.Template/uri/https%3A%2F%2Fraw.githubusercontent.com%2FADefWebserver%2FBlazor-Blogs%2Fmain%2Fazuredeploy.json)

See: [Installing Blazor-Blogs on Microsoft Azure (Deploy To Azure Button Method)](https://blazorblogs.azurewebsites.net/ViewBlogPost/1008 "Installing Blazor-Blogs on Microsoft Azure")

See: [How to Use AI to Deploy and Update Your Blazor Blogs Website](https://blazorblogs.azurewebsites.net/ViewBlogPost/1015)

## Live example site: https://blazorblogs.azurewebsites.net
#### Also see: [Installing Blazor-Blogs on Microsoft Azure (Manual Method)](https://blazorblogs.azurewebsites.net/ViewBlogPost/1007 "Installing Blazor-Blogs on Microsoft Azure")

## Blazor Blogs 10.09.00

[Read the 10.06.00 release announcement](https://blazorblogs.azurewebsites.net/ViewBlogPost/1014)

![Blazor Blogs 10.06.00 home page](Docs/screenshots/10.06.00-home.png)

![Blazor Blogs 10.06.00 downloads page](Docs/screenshots/10.06.00-downloads.png)

### Features

#### 10.06.00 highlights

* Upgraded to .NET 11 with Aspire-based local development and Azure deployment.
* Responsive blog, article, administration, account, newsletter, and download pages.
* Search and category filters, configurable accent colors, custom header content,
  dynamic branding, and locally hosted variable fonts.
* Radzen HTML editing for rich posts, summaries, newsletters, and site headers.
* Google sign-in configured from the administration settings.
* Self-service newsletter subscriptions, preferences, unsubscribe/resubscribe, and
  resumable campaign delivery.
* Free and paid downloads with protected files, Stripe Checkout, guest purchases,
  Stripe Tax, purchase history, refunds, and download-link resend support.
* 10.00.00 through 10.06.00 database scripts, including newsletter, Stripe,
  appearance, and file-description updates.
* Safe connection-string migration to `appsettings.Local.json`, incremental schema
  upgrades, and persistent user-content paths.
* Deployment scripts, Aspire infrastructure, CI, and focused automated tests.

#### 10.07.00 and 10.08.00 highlights

* Blog posts emit crawler-visible canonical, Open Graph, and X/Twitter metadata in
  the initial HTML, with a safe description and image fallback chain.
* Administrators can optionally expose a no-JavaScript Google site-search form.
* Administrators can import, preview, activate, deactivate, and delete validated
  non-executable CSS/asset themes stored with persistent user content.
* Deterministic feature verification and external evidence ownership are tracked in
  [Docs/Feature-Test-Matrix.md](Docs/Feature-Test-Matrix.md).

#### 10.09.00 highlights

* AI assistants such as Claude can administer the site through an MCP server at
  `/mcp`. It is off until an administrator turns it on. See
  [Administration with an AI assistant](#administration-with-an-ai-assistant).
* Changes that delete something, email people, or touch users, settings or the theme
  wait until an administrator approves them on the website.
* The last administrator can no longer be deleted, demoted or set to "not confirmed".
* An email that cannot be built or sent is reported as an error, and resending a
  purchase says how many emails were sent, held back or failed.

#### Core capabilities

* Supports unlimited bloggers, posts, tags, and categories.
* Rich text editing with image uploads.
* [Open Live Writer and Windows Live Writer support](https://blazorblogs.azurewebsites.net/ViewBlogPost/1005).
* [Disqus integration for blog comments](https://blazorblogs.azurewebsites.net/ViewBlogPost/1004).
* User administration, roles, registration, email verification, account recovery,
  and account lockout.
* Custom privacy, terms, logos, site URLs, application headers, and accent colors.
* Optional Google site search and persistent, administrator-managed visual themes.
* Downloads, purchases, newsletters, RSS feeds, application logs, and DotNetNuke
  blog import.

### Social previews and site search

Blog post pages use the configured **Site base URL** for canonical and share URLs,
falling back to the request origin when no valid public URL is configured. Preview
descriptions are normalized from the summary, then the post body, then the site name.
The first safe post image is preferred, followed by the application logo and the
repository default.

Google site search is disabled by default. Enable **Google site search** in
Settings to render a native GET form. User-entered terms are encoded and scoped with
one trusted `site:` restriction derived from the configured public base URL.

### Theming your site

Every Blazor Blogs site can have its own look without changing any code. The example
below is a site moved from an old DNN installation: a theme package brings back its
script logo, colors, fonts, menu styling and pink post titles, and the accent color
setting turns the buttons and highlights pink.

![A Blazor Blogs site with a custom theme: script logo, pink accent color and post titles](Docs/screenshots/theme-example.png)

There are two levels of theming, and both are done by an administrator in
**Administration > Settings**.

**1. Quick changes, no files needed**

* **Theme accent color**: pick a color, or type a hex value such as `#FF0066`. It is
  used for primary buttons, badges, highlights, the logo mark and progress bars.
* **Application Logo**: select an image from your uploaded files to show in the top bar.
* Click **Save changes**.

**2. A theme package, for full control**

A theme package is a ZIP file with a stylesheet and any images or fonts it uses.

1. Create a folder with this layout:

   ```text
   theme.json
   theme.css
   assets/
     logo.png
   ```

2. Describe the theme in `theme.json`. List every file in `assets/` that the stylesheet uses:

   ```json
   {
     "name": "My Theme",
     "slug": "my-theme",
     "version": "1.0.0",
     "stylesheet": "theme.css",
     "assets": [
       "assets/logo.png"
     ]
   }
   ```

3. Write `theme.css`. The simplest themes only change the `--bb-*` CSS variables that
   the built-in styles use, and can then restyle any part of the page:

   ```css
   :root {
       --bb-bg: #f1f6f9;           /* page background */
       --bb-surface: #ffffff;      /* cards and panels */
       --bb-border: #c3d4df;
       --bb-text: #2e3d47;
       --bb-muted: #4c6171;
       --bb-link: #3e81b5;
       --bb-link-hover: #dd0000;
       --bb-radius: 10px;
   }

   body, .bb-app h1, .bb-app h2 {
       font-family: Verdana, Arial, Helvetica, sans-serif;
   }

   /* show an image from the package as the top-bar logo
      (the img is only rendered once an Application Logo is set in Settings) */
   .bb-brand img {
       content: url("assets/logo.png");
       max-height: 64px;
   }

   /* color post titles with the accent color chosen in Settings */
   .post-card h2 a {
       color: var(--bb-accent);
   }
   ```

   Other variables you can set are `--bb-meta`, `--bb-input-border`, `--bb-shadow`,
   `--bb-control-radius`, `--bb-danger`, `--bb-warning`, `--bb-success` and
   `--bb-admin-bg`. Use your browser's developer tools to find the `bb-` class names
   of anything else you want to restyle (for example `.bb-topbar`, `.bb-primary-nav`
   and `.post-card`).

4. Zip the **contents** of the folder, so `theme.json` and `theme.css` sit at the root
   of the ZIP rather than inside a subfolder.
5. In **Settings > Theme packages**, choose the ZIP and click **Import**.
6. Click **Preview** to check the theme's colors, fonts and top bar on a private,
   administrator-only page. The preview page doesn't show your posts, so rules for
   pages such as the post list only show once the theme is active. When it looks right,
   go back to Settings and click **Activate**. You can **Deactivate** at any time.

Themes are stored with your uploaded content, so when `Storage:UserContentPath` is
configured (Aspire and Deploy to Azure installations set it for you) they stay active
through upgrades and clean deployments. See [Backups and user content](#backups-and-user-content). To go back to the built-in look, click **Deactivate**. To change a theme,
raise its `version`, import the new ZIP and activate it.

The rules the server enforces on theme packages are listed below.

### Theme packages

Theme packages are administrator-only ZIP archives containing exactly:

```text
theme.json
theme.css
assets/
  <allow-listed-static-files>
```

`theme.json` has this shape:

```json
{
  "name": "Example Theme",
  "slug": "example-theme",
  "version": "1.0.0",
  "stylesheet": "theme.css",
  "assets": [
    "assets/example.webp"
  ]
}
```

The slug must be lowercase kebab case, at most 50 characters, and the version must
be `major.minor.patch`. The archive is limited to 10 MiB compressed, 20 MiB expanded,
and 250 entries. `theme.css` is limited to 1 MiB and `theme.json` to 32 KiB. Assets may
use `.avif`, `.gif`, `.jpeg`, `.jpg`, `.png`, `.webp`, `.woff`, or `.woff2`; SVG and
executable content are not accepted.

Themes are CSS/static assets only. The server rejects executable files, traversal,
links, duplicate paths, invalid file signatures, external CSS imports, remote or
data URLs, and references to files not declared by the manifest. Imports are inactive
until an administrator explicitly activates them. Preview URLs are private to
administrators, temporary, and marked `noindex`.

Packages are stored at:

```text
<Storage:UserContentPath>\public\themes\<slug>\<package-id>
```

If `Storage:UserContentPath` is not configured, the existing web root's `themes`
folder is used. Uploaded themes are excluded from clean publish/deployment packages
and remain on the configured persistent filesystem. To deactivate a theme and
restore the built-in appearance, use **Deactivate** in Settings. An active theme
must be deactivated before it can be deleted. If an active package becomes
unavailable, the application logs its package ID and falls back to built-in styles.

### Administration with an AI assistant

The site has a server for the
[Model Context Protocol](https://modelcontextprotocol.io) with 54 tools. An assistant
can write posts, categories and newsletters, look at settings, users, purchases and
logs, and ask for changes that you approve.

**Connect**

1. Open **Administration > Assistants** and check **Assistants may use this site**.
2. Create an access token. **Read only** can look at things; **Full** can also write
   and ask for changes. The token is shown once and acts in your name.
3. For Claude Code, run the command that the page shows:

   ```text
   claude mcp add --transport http blazor-blogs https://<your-site>/mcp --header "Authorization: Bearer <token>"
   ```

   For a custom connector in Claude, use the address `https://<your-site>/mcp` and the
   request header `Authorization: Bearer <token>`. The site must be reachable from the
   internet, and on Team and Enterprise plans all members share the header.

**What happens at once, and what waits**

| At once | Waits for your approval on the website |
|---|---|
| Create and edit posts, categories and newsletters. Posts are public at once | Delete anything |
| Create a folder, edit a download, create a campaign | Send a campaign or any other email |
| Create an upload link, where you choose the file in your browser | Change users, settings, payments or the theme |

An approved campaign is sent in batches of 20, while the assistant keeps asking for the
next one. To stop it, tell the assistant to cancel the request, or revoke its token on the
Assistants page. A batch that is running then stops before its next email. Passwords and keys can only be set on the website. A tool cannot add scripts
to a post, a newsletter or the site header.

**Safety**

* Revoke a token on the Assistants page. It also stops working when its owner is no
  longer an administrator.
* The Assistants page lists every change with the token and the result, and keeps the
  old text of edited posts, newsletters, categories and downloads for 180 days.
* What an assistant reads goes to the company that runs it. That can include names,
  email addresses, purchases and log lines.
* `/mcp` needs HTTPS. Behind a proxy that ends HTTPS, set
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`. Set a **Site base URL** in Settings, so
  that links in emails and for approvals have the public address.

**Configuration.** All keys are optional and belong to the section `Mcp`, for example
`Mcp__Disabled=true` as an environment variable.

| Key | Default | Meaning |
|---|---|---|
| `Disabled` | `false` | Turns the feature off, whatever the page says |
| `RequestsPerMinute`, `WritesPerMinute` | `120`, `30` | Limits for each token |
| `ApprovalHours` | `24` | How long a request waits, and how long a campaign may be sent after approval |
| `UploadLinkMinutes` | `60` | How long an upload link works |
| `CampaignBatchSize`, `CampaignBatchSeconds` | `20`, `45` | Limits of one batch |
| `AuditDays`, `RequestDays` | `180`, `30` | How long activity and requests are kept |
| `AllowedFrameHosts` | YouTube and Vimeo | Hosts whose videos a tool may embed |

### Installing

1) Create a Database
2) Deploy the code to Azure or IIS
3) Run the application by navigating to the root page in the web browser
4) The Install Wizard will show and guide you though installing the application

### Local development with Aspire

Requirements: .NET 11, Aspire CLI 13.6.5, and Docker Desktop or another compatible container runtime.

```powershell
aspire run
```

The AppHost starts a persistent SQL Server container and the `BlazorBlogs` website. The
connection string is injected by Aspire; the install wizard goes directly to database
script setup without asking for a connection string. SQL data survives AppHost restarts
through its named data volume. To verify the deployment graph without connecting to
Azure:

```powershell
aspire publish --list-steps --non-interactive
aspire deploy --list-steps --non-interactive
```

The normal web project remains independently runnable with an
`appsettings.Local.json` file. That file is local-only, excluded from Git and publish,
and is never overwritten by a later application update.

### Deploying with Aspire

The Aspire deployment model provisions Azure SQL Database on the non-pausing `Basic`
SKU, a user-assigned managed identity, and a Windows App Service plan/site on `B1`.
The site uses Always On, a managed-identity SQL connection, and persistent
`%HOME%\data\BlazorBlogs` storage. It intentionally does not deploy a container or
create a container registry.

Prerequisites are Azure CLI, PowerShell 7, an Azure sign-in with permission to deploy
the resources, and Aspire Azure subscription/resource-group/location configuration.
Review the graph first:

```powershell
aspire publish --non-interactive
```

Then run:

```powershell
aspire deploy
```

Supply a globally unique `websiteName` and `B1` (the default) when prompted. The
`deploy-website-code` pipeline step runs after `website` provisioning and deploys a
clean zip produced from the website project. The first visit completes the same SQL
script wizard as a self-hosted installation; later updates run only newer schema
scripts.

For a code-only update or rollback:

```powershell
./deploy/Deploy-Website.ps1 -ResourceGroup <resource-group> -WebsiteName <site>
./deploy/Deploy-Website.ps1 -WebsiteName <site> -ZipPath ./artifacts/site-<timestamp>.zip
```

`-ZipPath` skips publishing and deploys the existing package. Before every newly
published package is uploaded, the script refuses content under `wwwroot/uploads`,
`wwwroot/blogs`, `wwwroot/themes`, `wwwroot/files`, or `PrivateFiles`. Azure zip deployment uses
`--clean false`, so user content already present in the site folder is not wiped.

The Windows .NET 11 production path, managed-identity SQL design, repeat deployment,
upgrade wizard, protected user-content preservation, and rollback package flow have
been verified against a live Azure deployment. Existing installations remain
responsible for backing up their database and persistent user content.

### Deploy to Azure button and existing button sites

The button uses `azuredeploy.json`, SQL authentication, and repository source
deployment. It now targets .NET 11, defaults to a `B1` plan and `Basic` Azure SQL,
sets the persistent user-content path, and accepts a `repoBranch` parameter for
release validation. The App Service source build for .NET 11 still requires live
Azure proof; use Aspire deployment if the platform has not enabled that SDK yet.

Existing button sites that only sync source do not need to redeploy the template.
Their App Service settings and SQL tier remain unchanged, and the application has safe
defaults. If you redeploy the template, enter the site's current plan SKU, database
edition, and service objective so an existing database is not unintentionally
re-tiered. After enabling the external content path, first start copies missing
existing uploads but never replaces files already in the persistent root.

### Backups and user content

Back up the database and the configured `Storage:UserContentPath` separately. Azure
Aspire/button deployments store that content in:

```text
%HOME%\data\BlazorBlogs\public\uploads
%HOME%\data\BlazorBlogs\public\blogs
%HOME%\data\BlazorBlogs\public\themes
%HOME%\data\BlazorBlogs\private\downloads
```

Self-hosted installations without `Storage:UserContentPath` retain the existing
`wwwroot\uploads`, `wwwroot\blogs`, and `PrivateFiles` layout. Restore files and
database rows together to a matching point in time; publishing or zip deployment is
not a database backup and must not be used as one. The Aspire deployment keeps the
database in Azure SQL and performs only incremental schema-script upgrades.

### Upgrading an existing installation

1. Back up the database and all user-content folders.
2. Deploy the new application files without deleting the site folder or local
   `appsettings.Local.json`.
3. An existing `appsettings.json` connection is migrated once into
   `appsettings.Local.json` when the content folder is writable. Environment-provided
   connection strings take precedence and do not create a local file.
4. Browse to the site, sign in as an administrator, and allow the install/upgrade
   wizard to run the next numbered SQL scripts.

If an older self-hosted deployment overwrites `appsettings.json` before local-file
migration was established, enter the old connection once in the install form. The
upgrade runner detects the stored `VersionNumber` and applies only newer scripts, so
existing rows are retained.

### Helpful Articles

* [Installing Blazor-Blogs on Microsoft Azure (Deploy To Azure Button Method)](https://blazorblogs.azurewebsites.net/ViewBlogPost/1008 "Installing Blazor-Blogs on Microsoft Azure")
* [Installing Blazor-Blogs on Microsoft Azure (Manual Method)](https://blazorblogs.azurewebsites.net/ViewBlogPost/1007 "Installing Blazor-Blogs on Microsoft Azure")
* [Upgrading Blazor Blogs](https://blazorblogs.azurewebsites.net/ViewBlogPost/1013)
* [Uploading Images With The Blazor Rich Text Editor](https://blazorhelpwebsite.com/ViewBlogPost/7 "Uploading Images With The Blazor Rich Text Editor")
* [Creating Reusable Custom Blazor Controls](https://blazorhelpwebsite.com/ViewBlogPost/11 "Creating Reusable Custom Blazor Controls")
* [Creating A Rich Text Editor In Blazor Using Quill](https://blazorhelpwebsite.com/ViewBlogPost/12 "Creating A Rich Text Editor In Blazor Using Quill")
* [Importing Blogs From DotNetNuke Blogs](https://blazorblogs.azurewebsites.net/ViewBlogPost/1012 "Importing Blogs From DotNetNuke Blogs")

### Newsletter upgrade note

After upgrading, partially sent campaigns use the recipient's email address rather than the user name. A recipient created by an administrator with a non-email user name can therefore receive the campaign again if only an older user-name log row exists.

Uses the Radzen HTML editor for rich text editing.
