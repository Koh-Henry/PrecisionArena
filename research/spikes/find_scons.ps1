# Dot-source this. check_prereqs.ps1 and build_templates.ps1 share it, so what the check finds is what the build runs.
function Get-SconsCommand {
    if (Get-Command scons -ErrorAction SilentlyContinue) { return 'scons' }
    # `pip install --user scons` can leave the scons launcher off PATH while the module still works.
    if (Get-Command python -ErrorAction SilentlyContinue) {
        python -m SCons --version *> $null
        if ($LASTEXITCODE -eq 0) { return 'python -m SCons' }
    }
    return $null
}
