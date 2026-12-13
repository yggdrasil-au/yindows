#nullable enable
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.PreOs.Shell;

public sealed class PreOsConsoleLogSink : IKernelLogSink {
    private bool _isActive = true;

    /* :: :: Properties :: START :: */

    public bool IsActive {
        get => _isActive;
        set => _isActive = value;
    }

    /* :: :: Properties :: END :: */
    // //
    /* :: :: Methods :: START :: */

    public void Write(LogEntry entry, string formattedLine) {
        if (!_isActive) {
            return;
        }
        ShellOutput.WriteLine(formattedLine);
    }

    /* :: :: Methods :: END :: */
}
