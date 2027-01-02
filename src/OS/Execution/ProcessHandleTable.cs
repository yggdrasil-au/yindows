#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.OS;

namespace yggdrasilKernel.OS.Execution;

/// <summary>
/// Bounded per-process integer handle table enforcing explicit HandleRights
/// and non-widening duplication. Ready for both software sandboxes and future Ring-3 syscalls.
/// </summary>
public sealed class ProcessHandleTable : IHandleTable {
    public const int MaxHandles = 256;

    private sealed class HandleSlot {
        public HandleSlot(ProcessHandleEntry entry, object? payload) {
            Entry = entry;
            Payload = payload;
        }

        public ProcessHandleEntry Entry { get; }
        public object? Payload { get; }
    }

    private readonly Dictionary<int, HandleSlot> _slots = new();
    private int _nextHandle = 1;

    public int Count => _slots.Count;

    public int Allocate(HandleKind kind, HandleRights rights, string description, object? payload = null) {
        if (_slots.Count >= MaxHandles) {
            return -1;
        }

        int handle = _nextHandle++;
        ProcessHandleEntry entry = new(handle, kind, rights, description ?? string.Empty);
        _slots[handle] = new HandleSlot(entry, payload);
        return handle;
    }

    public bool TryGet(int handle, HandleRights requiredRights, out ProcessHandleEntry? entry, out object? payload) {
        if (_slots.TryGetValue(handle, out HandleSlot? slot) && slot is not null) {
            if ((slot.Entry.Rights & requiredRights) == requiredRights) {
                entry = slot.Entry;
                payload = slot.Payload;
                return true;
            }
        }
        entry = null;
        payload = null;
        return false;
    }

    public int Duplicate(int handle, HandleRights? narrowedRights = null) {
        if (_slots.Count >= MaxHandles) {
            return -1;
        }
        if (!_slots.TryGetValue(handle, out HandleSlot? source) || source is null) {
            return -1;
        }
        if ((source.Entry.Rights & HandleRights.Duplicate) == 0) {
            return -1;
        }

        HandleRights granted = source.Entry.Rights;
        if (narrowedRights.HasValue) {
            granted &= narrowedRights.Value;
        }
        return Allocate(source.Entry.Kind, granted, source.Entry.Description, source.Payload);
    }

    public bool TryClose(int handle) {
        if (!_slots.TryGetValue(handle, out HandleSlot? slot) || slot is null) {
            return false;
        }
        if ((slot.Entry.Rights & HandleRights.Close) == 0) {
            return false;
        }
        return _slots.Remove(handle);
    }

    public IReadOnlyList<ProcessHandleEntry> ListHandles() {
        ProcessHandleEntry[] list = new ProcessHandleEntry[_slots.Count];
        int index = 0;
        foreach (HandleSlot slot in _slots.Values) {
            list[index++] = slot.Entry;
        }
        return list;
    }

    public void CloseAll() {
        _slots.Clear();
    }
}
