# Keep the preview tests and the shipping executable on the same embedded artwork.
$ErrorActionPreference='Stop'
"/resource:$PSScriptRoot\Prompt.xaml,Prompt.xaml"
"/resource:$PSScriptRoot\PlainPrompt.xaml,PlainPrompt.xaml"
"/resource:$PSScriptRoot\Panel.xaml,MainTheme.xaml"
"/resource:$PSScriptRoot\Cels\reactions.png,cel.reactions"
foreach($atlas in 'arm','wing','blink'){"/resource:$PSScriptRoot\Cels\$atlas.png,cel.$atlas"}
foreach($set in 'idle','climb','tap','keys','yes','no'){
    foreach($i in 0..3){
        $file=Join-Path $PSScriptRoot "Cels\$set$i.png"
        if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Missing sprite $file"}
        "/resource:$file,cel.$set$i"
    }
}
"$PSScriptRoot\DragonCels.cs"
"$PSScriptRoot\Prompt.cs"
