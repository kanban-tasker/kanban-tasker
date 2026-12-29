using System.Text.Json.Serialization;

namespace KanbanTasker.Shared.Dto
{
    public class TaskAttachmentDto
    {
        public int Id { get; set; }
        public int WorkspaceId { get; set; }
        public int TaskId { get; set; }
        [JsonIgnore]
        public int? UploadedByUserProfileId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string OriginalFileName { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public bool IsCloudAttachment { get; set; }
        [JsonIgnore]
        public string Sha256 { get; set; } = string.Empty;
        [JsonIgnore]
        public string StorageProvider { get; set; } = "local";
        [JsonIgnore]
        public string BlobContainer { get; set; } = string.Empty;
        [JsonIgnore]
        public string BlobName { get; set; } = string.Empty;
        [JsonIgnore]
        public string StoragePath { get; set; } = string.Empty;
        public string UploadStatus { get; set; } = "active";
        [JsonIgnore]
        public string ClientUploadId { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
        [JsonIgnore]
        public DateTimeOffset? UploadExpiresAt { get; set; }
        public DateTimeOffset? CompletedAt { get; set; }
        [JsonIgnore]
        public string StorageETag { get; set; } = string.Empty;
        [JsonIgnore]
        public string UploadFailureReasonCode { get; set; } = string.Empty;
        [JsonIgnore]
        public DateTimeOffset? DeletedAt { get; set; }
        [JsonIgnore]
        public virtual TaskDto? Task { get; set; }
    }
}
