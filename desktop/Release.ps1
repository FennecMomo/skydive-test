# Build-side only. The private key never enters the repository or package.
function Open-ReleaseKey([string]$Name) {
    $provider=[Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider
    if([Security.Cryptography.CngKey]::Exists($Name,$provider)){
        $key=[Security.Cryptography.CngKey]::Open($Name,$provider)
    }else{
        $settings=[Security.Cryptography.CngKeyCreationParameters]::new()
        $settings.Provider=$provider
        $settings.KeyUsage=[Security.Cryptography.CngKeyUsages]::Signing
        $settings.Parameters.Add([Security.Cryptography.CngProperty]::new('Length',[BitConverter]::GetBytes([int]3072),[Security.Cryptography.CngPropertyOptions]::None))
        $key=[Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::Rsa,$Name,$settings)
        Write-Host "Created a user-scoped Windows signing key: $Name"
    }
    try{[Security.Cryptography.RSACng]::new($key)}finally{$key.Dispose()}
}

function Get-ReleasePublic([Security.Cryptography.RSA]$Signer) {
    $p=$Signer.ExportParameters($false)
    [Convert]::ToBase64String($p.Modulus)+'.'+[Convert]::ToBase64String($p.Exponent)
}

function Get-SchedulerRevision([string]$Root,[string]$Kind) {
    # Only the package version can change without a restart. Any change to the
    # scheduler, dependency lock, compiler or profile forces a fresh scheduler.
    $hash=[Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    try{
        $service=Join-Path $Root 'service'
        $compiler=(& rustc -vV) -join "\n"
        $hash.AppendData([Text.Encoding]::UTF8.GetBytes($Kind+$compiler))
        $src=@(Get-ChildItem "$service\src" -Recurse -File -Filter '*.rs')+@(Get-Item "$service\Cargo.toml","$service\Cargo.lock")
        foreach($entry in $src|Sort-Object FullName){
            $name=[IO.Path]::GetRelativePath($service,$entry.FullName)
            $data=[IO.File]::ReadAllText($entry.FullName).Replace([string][char]13,'')
            $data=$data -replace '(?m)(name = "skydive-service"\nversion = )"[^"]+"','$1"RELEASE"'
            $hash.AppendData([Text.Encoding]::UTF8.GetBytes($name+$data))
        }
        [Convert]::ToHexString($hash.GetHashAndReset()).ToLowerInvariant()
    }finally{$hash.Dispose()}
}

function Write-ReleaseManifest([string]$Stage,[string]$Version,[string]$Core,[Security.Cryptography.RSA]$Signer) {
    $assets=foreach($f in Get-ChildItem -LiteralPath $Stage -Recurse -File|Sort-Object FullName){
        $path=[IO.Path]::GetRelativePath($Stage,$f.FullName).Replace('\','/')
        [ordered]@{path=$path;bytes=$f.Length;sha256=(Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
    }
    $manifest=[ordered]@{schema=1;appId='SkydiveService.Update';platform='win-x64';version=$Version;core=$Core;files=@($assets)}
    $bytes=[Text.Encoding]::UTF8.GetBytes(($manifest|ConvertTo-Json -Depth 5 -Compress))
    $sig=$Signer.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllBytes("$Stage\release.json",$bytes)
    [IO.File]::WriteAllBytes("$Stage\release.sig",$sig)
}
