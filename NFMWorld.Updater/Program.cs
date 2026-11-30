using NFMWorld.Updates;

using var progress = new InstallProgress();
var install = Task.Run(() => HelperProgram.RunAsync(args, progress));
Task.WhenAny(install, progress.Window).GetAwaiter().GetResult();

// SDL owns the entry thread while the helper installs on a worker.
if (progress.Window.IsCompletedSuccessfully)
    DesktopInstallWindow.Run(progress, install);

return install.GetAwaiter().GetResult();
