#nullable enable
using System;
using System.Collections.Generic;

namespace yggdrasilKernel.Contracts.OS;

public enum ClipboardContentKind {
    Empty = 0,
    PlainText = 1,
    FileDropList = 2,
    SensitiveSecret = 3,
}

public sealed record ClipboardFileDrop(string[] Paths, bool IsMove);

public sealed record ClipboardEntrySummary(
    int EntryId,
    ClipboardContentKind Kind,
    string PreviewText,
    DateTime CreatedUtc,
    bool IsEncrypted,
    bool IsSensitive
);

public interface IClipboardService {
    bool IsLocked { get; }
    bool IsEncrypted { get; }
    ClipboardContentKind CurrentKind { get; }
    bool SetText(string text, bool isSensitive = false, int ttlSeconds = 45);
    bool TryGetText(out string text);
    bool SetFiles(IReadOnlyList<string> paths, bool isMove);
    bool TryGetFiles(out ClipboardFileDrop? files);
    IReadOnlyList<ClipboardEntrySummary> GetHistory(int maxCount = 20);
    bool RestoreHistoryEntry(int entryId);
    void Clear();
    void PurgeExpired(DateTime utcNow);
    void SetLocked(bool locked);
    void OnSignOut();
}
