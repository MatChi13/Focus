#requires -Version 7.0
# Test signature for the staged build only. Do not change system trust.
$ErrorActionPreference = 'Stop'
$binary = Join-Path (Split-Path -Parent $PSScriptRoot) 'Focus.next.exe'
if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'First run .\build.ps1 -Stage' }
$subject = 'CN=Focus Local Test Signing'
$cert = Get-ChildItem -Path Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $subject -and $_.Issuer -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt (Get-Date).AddDays(1) } |
    Sort-Object NotAfter -Descending | Select-Object -First 1
if (!$cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -HashAlgorithm SHA256 -KeyAlgorithm RSA -KeyLength 3072 -KeyExportPolicy NonExportable -CertStoreLocation Cert:\CurrentUser\My -NotAfter (Get-Date).AddYears(1)
}
foreach ($store in 'CurrentUser','LocalMachine') {
    foreach ($scope in 'Root','TrustedPublisher','TrustedPeople') {
        if (Test-Path "Cert:\$store\$scope\$($cert.Thumbprint)") { throw 'Refusing a trusted signer for this test build.' }
    }
}
$null = Set-AuthenticodeSignature -LiteralPath $binary -Certificate $cert -HashAlgorithm SHA256 -IncludeChain Signer
$signature = Get-AuthenticodeSignature -LiteralPath $binary
if ($signature.SignerCertificate.Thumbprint -ne $cert.Thumbprint -or $signature.Status -in 'HashMismatch','NotSigned') {
    throw "Signature failed ($($signature.Status))."
}
$signature | Select-Object Status,StatusMessage,@{n='Signer';e={$_.SignerCertificate.Subject}},@{n='Thumbprint';e={$_.SignerCertificate.Thumbprint}}
