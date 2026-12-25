<#
.SYNOPSIS
  Crea la clave con la que se firman las versiones de FABX. Se hace una sola vez, en el PC de quien las publica.

.DESCRIPTION
  La clave privada nunca pasa por GitHub ni por ningún archivo del repositorio:
  - una copia se queda en el almacén de claves de Windows de este usuario, protegida con una contraseña que pide Windows cada vez que se
    firma, y no se puede sacar de ahí;
  - otra, de seguridad, se guarda en el archivo que elijas (un USB que guardes en un cajón). Sin ella, si este PC se rompe, los FABX
    instalados no aceptarían ninguna versión más.
  Al final escribe la clave pública, que es la que va en src\FABX.Tray\ReleaseSignature.cs.

.PARAMETER RestoreFrom
  La copia de seguridad: vuelve a poner la misma clave en un PC nuevo.
#>
[CmdletBinding()]
param([string]$RestoreFrom)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Core, System.Windows.Forms
$name = 'FABX releases'
$store = [System.Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider
$kind = [System.Security.Cryptography.CngAlgorithm]::ECDsaP256
$private = New-Object System.Security.Cryptography.CngKeyBlobFormat 'ECCPRIVATEBLOB'
$public = [System.Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob

if ([System.Security.Cryptography.CngKey]::Exists($name, $store)) { throw "Este PC ya tiene la clave '$name'. No se ha hecho nada." }

if ($RestoreFrom) {
    $blob = [Convert]::FromBase64String((Get-Content -LiteralPath $RestoreFrom | Where-Object { $_ -match '^[A-Za-z0-9+/=]{100,}$' } | Select-Object -First 1))
}
else {
    $once = New-Object System.Security.Cryptography.CngKeyCreationParameters
    $once.ExportPolicy = [System.Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
    # [NullString]: PowerShell convierte $null en un nombre vacío, y Windows guardaría esta clave en el disco, sin contraseña.
    $key = [System.Security.Cryptography.CngKey]::Create($kind, [NullString]::Value, $once)
    if (-not $key.IsEphemeral) { $key.Delete(); throw 'La clave temporal no se ha quedado solo en memoria. No se ha hecho nada.' }
    $blob = $key.Export($private)
    $key.Dispose()

    $dialog = New-Object System.Windows.Forms.SaveFileDialog
    $dialog.Title = 'Guarda la copia de seguridad en un USB'
    $dialog.FileName = 'FABX-clave-de-firma.txt'
    $dialog.Filter = 'Texto (*.txt)|*.txt'
    $owner = New-Object System.Windows.Forms.Form -Property @{ TopMost = $true }
    if ($dialog.ShowDialog($owner) -ne 'OK') { throw 'Sin copia de seguridad no se crea la clave. No se ha hecho nada.' }
    $text = @(
        'Copia de seguridad de la clave con la que se firman las versiones de FABX.',
        'Quien tenga esta línea puede firmar una versión falsa: guárdala como la llave de casa y no la subas a internet.',
        'Para usarla en otro PC: tools\release\New-SigningKey.ps1 -RestoreFrom <este archivo>',
        [Convert]::ToBase64String($blob))
    [System.IO.File]::WriteAllLines($dialog.FileName, $text, (New-Object System.Text.UTF8Encoding($true)))
    $RestoreFrom = $dialog.FileName
}

$settings = New-Object System.Security.Cryptography.CngKeyCreationParameters
$settings.Provider = $store
$settings.ExportPolicy = [System.Security.Cryptography.CngExportPolicies]::None
$settings.UIPolicy = New-Object System.Security.Cryptography.CngUIPolicy(
    [System.Security.Cryptography.CngUIProtectionLevels]::ForceHighProtection, $name, 'La clave con la que firmas las versiones de FABX.')
$settings.Parameters.Add((New-Object System.Security.Cryptography.CngProperty('ECCPRIVATEBLOB', $blob, [System.Security.Cryptography.CngPropertyOptions]::None)))
Write-Host 'Windows te va a pedir una contraseña para la clave: te la pedirá cada vez que firmes una versión.'
try { $kept = [System.Security.Cryptography.CngKey]::Create($kind, $name, $settings) }
catch {
    Write-Host "La copia de seguridad está guardada, pero Windows no ha guardado la clave (¿cancelaste la contraseña?). Para seguir con la misma, repite la orden añadiendo:  -RestoreFrom `"$RestoreFrom`""
    throw
}
finally { [Array]::Clear($blob, 0, $blob.Length) }

$point = $kept.Export($public)   # cabecera de 8 bytes, X e Y
$kept.Dispose()
Write-Host ''
Write-Host 'Hecho. La clave pública (no es secreta) es:'
Write-Output ([Convert]::ToBase64String($point, 8, 64))
