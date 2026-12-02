using System.Text.Json.Serialization;

namespace Rabisco.Services;

[JsonSerializable(typeof(AppSettings.Data))]
[JsonSerializable(typeof(TimerState))]
[JsonSerializable(typeof(ImageCardData))]
[JsonSerializable(typeof(BackupService.Manifest))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
