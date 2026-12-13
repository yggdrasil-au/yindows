#nullable enable
using CKSys = Cosmos.Kernel.System;
using yggdrasilKernel.Boot;

namespace yggdrasilKernel;

public class YggdrasilKernel : CKSys.Kernel {
    private readonly BootCoordinator _bootCoordinator;

    /* :: :: Constructors :: START :: */

    public YggdrasilKernel() {
        _bootCoordinator = new BootCoordinator(KernelServices.CreateDefault(), () => Stop());
    }

    /* :: :: Constructors :: END :: */
    // //
    /* :: :: Kernel Lifecycle :: START :: */

    public override void Start() {
        base.Start();
    }

    protected override void OnBoot() {
        base.OnBoot();
        _bootCoordinator.OnBoot();
    }

    protected override void BeforeRun() {
        _bootCoordinator.BeforeRun();
    }

    protected override void Run() {
        _bootCoordinator.Run(Stopped);
    }

    /* :: :: Kernel Lifecycle :: END :: */
}
