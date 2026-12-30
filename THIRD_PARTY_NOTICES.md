# Third-party notices

Official Kanban Tasker icons and logos are covered separately in ARTWORK.md in the source repository. You may use them for private builds and contributions. Use your own name and artwork for an independent release or hosted service.

The [MIT license](LICENSE.txt) covers original project code. Third-party software, fonts, icons and brands retain their respective terms. Use distinct branding for independent releases.

Windows SDKs and system symbols have their own terms. Obtain them through supported installers. The example runs PostgreSQL and Keycloak and optionally Azurite. Review the selected images before redistribution.

Windows packages include the Microsoft.Identity.Client.NativeInterop broker runtime and WebView2 components. Keep the NativeInterop license, the WebView2 license and its upstream notices from [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt) with any copies. Review the resolved package versions again before distribution.

The API uses unmodified WebPush 1.0.12. Its [corresponding source](https://github.com/web-push-libs/web-push-csharp/tree/7559742239db3ef5c65aeaac4cbc224a0214acc6) is available under MPL 2.0. The license text and the separate notices for BouncyCastle.Cryptography and [Portable.BouncyCastle](https://github.com/onovotny/bc-csharp/blob/7330878834b967b177519b05b771d34a4a172e53/License.html) are included in [THIRD_PARTY_LICENSES.txt](THIRD_PARTY_LICENSES.txt).

## Earlier Windows code

Parts of the Windows views, converters and shared presentation code build on KanbanBoardUWP. Its [original MIT notice](THIRD_PARTY_LICENSES.txt) applies to those portions. Keep it with source copies and binary distributions.

## Dependency references

This table covers direct declarations, tests and build inputs. The [license and notice texts](THIRD_PARTY_LICENSES.txt) include additional locked packages where available. Before distributing a binary, site or image, reconcile its exact contents with the resolved dependency graph and include all applicable terms.

| Dependency | Version or revision | Scope | Terms or source |
|---|---|---|---|
| `actions/checkout` | de0fac2e4500dabe0009e67214ff5f5447ce83dd | Verification | [Upstream license](https://raw.githubusercontent.com/actions/checkout/de0fac2e4500dabe0009e67214ff5f5447ce83dd/LICENSE) |
| `actions/setup-dotnet` | 26b0ec14cb23fa6904739307f278c14f94c95bf1 | Verification | [Upstream license](https://raw.githubusercontent.com/actions/setup-dotnet/26b0ec14cb23fa6904739307f278c14f94c95bf1/LICENSE) |
| `.NET SDK` | 10.0.100 | Build | See upstream distribution |
| `mcr.microsoft.com/azure-storage/azurite` | 3.36.0 | Container | See upstream distribution |
| `mcr.microsoft.com/dotnet/aspnet` | 10.0 | Container | See upstream distribution |
| `mcr.microsoft.com/dotnet/sdk` | 10.0 | Container | See upstream distribution |
| `postgres` | 18 | Container | See upstream distribution |
| `quay.io/keycloak/keycloak` | 26.5.5 | Container | See upstream distribution |
| `AWSSDK.S3` | 4.1.100.2 | Project | Apache-2.0 |
| `Asp.Versioning.Mvc` | 10.0.0 | Project | MIT |
| `Asp.Versioning.Mvc.ApiExplorer` | 10.0.0 | Project | MIT |
| `Azure.Extensions.AspNetCore.DataProtection.Blobs` | 1.5.4 | Project | MIT |
| `Azure.Extensions.AspNetCore.DataProtection.Keys` | 1.6.4 | Project | MIT |
| `Azure.Identity` | 1.21.0 | Project | MIT |
| `Azure.Monitor.OpenTelemetry.AspNetCore` | 1.4.0 | Project | MIT |
| `Azure.Storage.Blobs` | 12.26.0 | Project | MIT |
| `CommunityToolkit.Labs.WinUI.Controls.MarkdownTextBlock` | 0.1.251217-build.2433 | Project | MIT |
| `CommunityToolkit.Mvvm` | 8.4.2 | Project | MIT |
| `CommunityToolkit.WinUI.Behaviors` | 8.2.251219 | Project | MIT |
| `CommunityToolkit.WinUI.Controls.Primitives` | 8.2.251219 | Project | MIT |
| `CommunityToolkit.WinUI.Controls.SettingsControls` | 8.2.251219 | Project | MIT |
| `DocumentFormat.OpenXml` | 3.3.0 | Project | MIT |
| `Google.Apis.Auth` | 1.75.0 | Project | Apache-2.0 |
| `MailKit` | 4.17.0 | Project | MIT |
| `MaxMind.GeoIP2` | 6.1.0 | Project | Apache-2.0 |
| `Microsoft.AspNetCore.Authentication.OpenIdConnect` | 10.0.14 | Project | MIT |
| `Microsoft.AspNetCore.Mvc.Testing` | 10.0.0 | Test | MIT |
| `Microsoft.AspNetCore.OpenApi` | 10.0.9 | Project | MIT |
| `Microsoft.Azure.StackExchangeRedis` | 3.3.1 | Project | MIT |
| `Microsoft.Bcl.Cryptography` | 10.0.16 | Project | MIT |
| `Microsoft.Bcl.Memory` | 10.0.8 | Project | MIT |
| `Microsoft.EntityFrameworkCore` | 10.0.14 | Project | MIT |
| `Microsoft.EntityFrameworkCore.Design` | 10.0.14 | Build | MIT |
| `Microsoft.EntityFrameworkCore.SqlServer` | 10.0.14 | Project | MIT |
| `Microsoft.EntityFrameworkCore.Sqlite` | 10.0.14 | Project | MIT |
| `Microsoft.EntityFrameworkCore.Tools` | 10.0.14 | Build | MIT |
| `Microsoft.Extensions.Caching.StackExchangeRedis` | 10.0.0 | Project | MIT |
| `Microsoft.Extensions.Configuration` | 10.0.7 | Project | MIT |
| `Microsoft.Extensions.Configuration.Abstractions` | 10.0.7 | Project | MIT |
| `Microsoft.Extensions.Configuration.FileExtensions` | 10.0.7 | Project | MIT |
| `Microsoft.Extensions.Configuration.Json` | 10.0.7 | Project | MIT |
| `Microsoft.Extensions.DependencyInjection` | 10.0.14 | Project | MIT |
| `Microsoft.Extensions.Hosting` | 10.0.7 | Project | MIT |
| `Microsoft.Extensions.Http` | 10.0.7 | Project | MIT |
| `Microsoft.Graph` | 5.105.0 | Project | Package license file |
| `Microsoft.Identity.Client` | 4.84.2 | Project | MIT |
| `Microsoft.Identity.Client.Broker` | 4.84.2 | Project | MIT |
| `Microsoft.Identity.Client.Extensions.Msal` | 4.84.2 | Project | MIT |
| `Microsoft.Identity.Client.NativeInterop` | 0.20.8 | Project | MIT |
| `Microsoft.Identity.Web` | 4.16.1 | Project | MIT |
| `Microsoft.Kiota.Abstractions` | 2.0.0 | Project | MIT |
| `Microsoft.ML.Tokenizers` | 2.0.0 | Project | MIT |
| `Microsoft.ML.Tokenizers.Data.O200kBase` | 2.0.0 | Project | MIT |
| `Microsoft.NET.Test.Sdk` | 18.0.0 | Test | MIT |
| `Microsoft.OpenApi` | 2.9.0 | Project | MIT |
| `Microsoft.Windows.SDK.BuildTools` | 10.0.28000.1839 | Project | [Package terms](https://aka.ms/WinSDKLicenseURL) |
| `Microsoft.WindowsAppSDK` | 2.4.0 | Project | Package license file |
| `ModelContextProtocol.AspNetCore` | 2.3.0 | Project | Apache-2.0 |
| `NLog` | 6.1.3 | Project | BSD-3-Clause |
| `NLog.Web.AspNetCore` | 6.1.3 | Project | BSD-3-Clause |
| `Newtonsoft.Json` | 13.0.4 | Project | MIT |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | 10.0.1 | Project | PostgreSQL |
| `Npgsql.OpenTelemetry` | 10.0.1 | Project | PostgreSQL |
| `OpenAI` | 2.12.0 | Project | MIT |
| `OpenIddict.EntityFrameworkCore` | 7.7.2 | Project | Apache-2.0 |
| `OpenIddict.Server.AspNetCore` | 7.7.2 | Project | Apache-2.0 |
| `OpenIddict.Validation.AspNetCore` | 7.7.2 | Project | Apache-2.0 |
| `OpenIddict.Validation.ServerIntegration` | 7.7.2 | Project | Apache-2.0 |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | 1.16.0 | Project | Apache-2.0 |
| `OpenTelemetry.Extensions.Hosting` | 1.16.0 | Project | Apache-2.0 |
| `OpenTelemetry.Instrumentation.AspNetCore` | 1.15.2 | Project | Apache-2.0 |
| `OpenTelemetry.Instrumentation.Http` | 1.15.1 | Project | Apache-2.0 |
| `OpenTelemetry.Instrumentation.Runtime` | 1.15.1 | Project | Apache-2.0 |
| `Postmark` | 5.3.0 | Project | MIT |
| `SQLitePCLRaw.bundle_e_sqlite3` | 3.0.3 | Project | Apache-2.0 |
| `Scalar.AspNetCore` | 2.14.11 | Project | MIT |
| `Sentry` | 7.0.0 | Project | MIT |
| `SkiaSharp` | 4.148.0 | Project | MIT |
| `SkiaSharp.NativeAssets.Linux.NoDependencies` | 4.148.0 | Project | MIT |
| `System.Security.Cryptography.Pkcs` | 10.0.13 | Project | MIT |
| `System.Security.Cryptography.Pkcs` | 9.0.21 | Project | MIT |
| `System.Security.Cryptography.Xml` | 10.0.13 | Project | MIT |
| `WebPush` | 1.0.12 | Project | [MPL-2.0 and source](https://github.com/web-push-libs/web-push-csharp/tree/7559742239db3ef5c65aeaac4cbc224a0214acc6) |
| `coverlet.collector` | 6.0.4 | Test | MIT |
| `xunit` | 2.9.3 | Test | Apache-2.0 |
| `xunit.runner.visualstudio` | 3.1.5 | Test | Apache-2.0 |
