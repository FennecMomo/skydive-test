# Keep the preview tests and the shipping executable on the same 24 embedded cels.
$ErrorActionPreference='Stop'
"/resource:$PSScriptRoot\Prompt.xaml,Prompt.xaml"
foreach($set in 'idle','climb','tap','keys','yes','no'){
    foreach($i in 0..3){
        $file=Join-Path $PSScriptRoot "Cels\$set$i.png"
        if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Missing sprite $file"}
        "/resource:$file,cel.$set$i"
    }
}
"$PSScriptRoot\DragonCels.cs"
"$PSScriptRoot\Prompt.cs"
