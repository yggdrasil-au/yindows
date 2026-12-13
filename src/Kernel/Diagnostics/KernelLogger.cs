#nullable enable
using System;
using System.Collections.Generic;
using Cosmos.Kernel.System.Diagnostics;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.Diagnostics;

public sealed class KernelLogger : IKernelLog {
    public const int RingBufferCapacity = 512;

    private readonly IClock? _clock;
    private readonly LogEntry[] _ringBuffer = new LogEntry[RingBufferCapacity];
    private int _writeIndex;
    private int _count;
    private IKernelLogSink? _sink;
    private bool _isWritingToSink;

    public KernelLogger(IClock? clock = null) {
        _clock = clock;
    }

    public void Log(LogLevel level, string source, string message) {
        DateTime timestamp = _clock is not null ? _clock.GetUtcNow() : DateTime.UtcNow;
        string safeSource = string.IsNullOrWhiteSpace(source) ? "Kernel" : source;
        string safeMessage = message ?? string.Empty;

        LogEntry entry = new(timestamp, level, safeSource, safeMessage);
        _ringBuffer[_writeIndex] = entry;
        _writeIndex = (_writeIndex + 1) % RingBufferCapacity;
        if (_count < RingBufferCapacity) {
            _count++;
        }

        string formatted = FormatLine(entry);
        Cosmos.Kernel.System.Diagnostics.Log.WriteString(formatted + "\n");

        IKernelLogSink? sink = _sink;
        if (sink is not null && !_isWritingToSink) {
            _isWritingToSink = true;
            try {
                sink.Write(entry, formatted);
            } catch (Exception ex) {
                Cosmos.Kernel.System.Diagnostics.Log.WriteString(
                    $"[KernelLogger] Sink write failed: {ex.Message}\n"
                );
            } finally {
                _isWritingToSink = false;
            }
        }
    }

    public void Debug(string source, string message) {
        Log(LogLevel.Debug, source, message);
    }

    public void Info(string source, string message) {
        Log(LogLevel.Info, source, message);
    }

    public void Warning(string source, string message) {
        Log(LogLevel.Warning, source, message);
    }

    public void Error(string source, string message) {
        Log(LogLevel.Error, source, message);
    }

    public IReadOnlyList<LogEntry> GetRecentEntries(int maxCount = RingBufferCapacity) {
        if (maxCount <= 0 || _count == 0) {
            return Array.Empty<LogEntry>();
        }

        int take = Math.Min(maxCount, _count);
        LogEntry[] result = new LogEntry[take];
        int startIndex = (_writeIndex - take + RingBufferCapacity) % RingBufferCapacity;
        for (int index = 0; index < take; index++) {
            result[index] = _ringBuffer[(startIndex + index) % RingBufferCapacity];
        }
        return result;
    }

    public void AttachSink(IKernelLogSink sink) {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    public void DetachSink() {
        _sink = null;
    }

    public static string FormatLine(LogEntry entry) {
        string levelText = entry.Level switch {
            LogLevel.Debug => "DEBUG",
            LogLevel.Info => "INFO",
            LogLevel.Warning => "WARN",
            LogLevel.Error => "ERROR",
            _ => "INFO",
        };
        DateTime t = entry.TimestampUtc;
        return $"[{t.Hour:D2}:{t.Minute:D2}:{t.Second:D2}][{levelText}][{entry.Source}] {entry.Message}";
    }
}
