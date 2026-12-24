#nullable enable
using System.Text;
using Cosmos.Kernel.Boot.Limine;

namespace yggdrasilKernel.Kernel.HAL;

public static class BootCommandLine {
    private const int MaxCmdlineBytes = 1024;

    public static unsafe string ReadKernelCommandLine() {
        byte* ptr = Limine.Cmdline;
        if (ptr == null) {
            return string.Empty;
        }

        int len = 0;
        while (len < MaxCmdlineBytes && ptr[len] != 0) {
            len++;
        }

        if (len == 0) {
            return string.Empty;
        }

        return Encoding.UTF8.GetString(ptr, len).Trim();
    }
}
