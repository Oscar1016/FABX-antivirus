<#
.SYNOPSIS
  Firma una versión de FABX ya compilada por GitHub: comprueba sus archivos y sube SHA256SUMS.txt.sig.

.DESCRIPTION
  1. Descarga todos los archivos de la versión (también si es un borrador).
  2. Comprueba que son los de SHA256SUMS.txt y que los compiló el workflow de este repositorio (gh attestation verify).
  3. Firma SHA256SUMS.txt con la clave de New-SigningKey.ps1: Windows pide la contraseña.
  4. Comprueba la firma con la clave pública que lleva FABX y la sube a la versión.
  No publica nada: eso se hace después.

.EXAMPLE
  .\tools\release\Sign-Release.ps1 0.7.0
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Core
$repository = 'Oscar1016/FABX-antivirus'
$tag = "v$Version"
$folder = Join-Path ([System.IO.Path]::GetTempPath()) ("fabx-sign-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $folder | Out-Null
try {
    gh release download $tag --repo $repository --dir $folder
    if ($LASTEXITCODE -ne 0) { throw "No se pudo descargar $tag." }
    $list = Join-Path $folder 'SHA256SUMS.txt'
    $named = @{}
    foreach ($line in Get-Content -LiteralPath $list) {
        if ($line -notmatch '^([0-9a-f]{64})  (\S+)$') { throw "SHA256SUMS.txt tiene una línea que no se entiende: $line" }
        $named[$Matches[2]] = $Matches[1]
    }
    foreach ($must in "FABX-$Version-x64-es.msi", "FABX-$Version-x64-en.msi") { if (-not $named[$must]) { throw "Falta $must en SHA256SUMS.txt." } }
    foreach ($file in Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -notin 'SHA256SUMS.txt', 'SHA256SUMS.txt.sig' }) {
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ne $named[$file.Name]) { throw "$($file.Name) no es el de SHA256SUMS.txt." }
    }
    foreach ($name in $named.Keys) { if (-not (Test-Path -LiteralPath (Join-Path $folder $name))) { throw "Falta el archivo $name." } }
    foreach ($file in $list, (Join-Path $folder "FABX-$Version-x64-es.msi"), (Join-Path $folder "FABX-$Version-x64-en.msi")) {
        gh attestation verify $file --repo $repository --signer-workflow "$repository/.github/workflows/build.yml" --source-ref "refs/tags/$tag" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "GitHub no certifica que $(Split-Path -Leaf $file) sea de ${tag}: no se firma." }
    }
    Write-Host "Los $($named.Count) archivos de FABX $Version son los que compiló GitHub."

    $bytes = [System.IO.File]::ReadAllBytes($list)
    $key = [System.Security.Cryptography.CngKey]::Open('FABX releases')
    $signer = New-Object System.Security.Cryptography.ECDsaCng $key
    $signature = $signer.SignData($bytes, [System.Security.Cryptography.HashAlgorithmName]::SHA256)

    $source = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\src\FABX.Tray\ReleaseSignature.cs') -Raw
    $public = [Convert]::ToBase64String($key.Export([System.Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob), 8, 64)
    if (-not $source.Contains("`"$public`"")) { throw 'FABX no lleva la clave pública de este PC: ninguno aceptaría esta firma.' }
    if (-not $signer.VerifyData($bytes, $signature, [System.Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'La firma no se comprueba.' }

    $signed = "$list.sig"
    [System.IO.File]::WriteAllText($signed, [Convert]::ToBase64String($signature) + "`n")
    gh release upload $tag $signed --repo $repository --clobber
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo subir la firma.' }
    Write-Host "FABX $Version está firmada. Falta publicarla."
}
finally { Remove-Item -Recurse -Force -LiteralPath $folder }
