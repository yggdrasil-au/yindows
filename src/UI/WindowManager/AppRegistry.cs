#nullable enable
using System;
using System.Collections.Generic;
using yggdrasilKernel.Contracts.UI;

namespace yggdrasilKernel.UI.WindowManager;

public sealed class AppRegistry : IAppRegistry {
    private readonly List<IAppDescriptor> _descriptors = new();
    private readonly Dictionary<string, IAppDescriptor> _byId = new(StringComparer.OrdinalIgnoreCase);

    public void Register(IAppDescriptor descriptor) {
        if (descriptor is null) {
            throw new ArgumentNullException(nameof(descriptor));
        }

        if (_byId.ContainsKey(descriptor.AppId)) {
            for (int index = 0; index < _descriptors.Count; index++) {
                if (string.Equals(_descriptors[index].AppId, descriptor.AppId, StringComparison.OrdinalIgnoreCase)) {
                    _descriptors[index] = descriptor;
                    break;
                }
            }
            _byId[descriptor.AppId] = descriptor;
            return;
        }

        _descriptors.Add(descriptor);
        _byId[descriptor.AppId] = descriptor;
    }

    public IReadOnlyList<IAppDescriptor> GetAll() {
        return _descriptors;
    }

    public bool TryGet(string appId, out IAppDescriptor? descriptor) {
        if (string.IsNullOrWhiteSpace(appId)) {
            descriptor = null;
            return false;
        }

        return _byId.TryGetValue(appId, out descriptor);
    }
}
