#requires -Version 7.6
# Run in a fresh pwsh process after a Release build. No credentials or requests are used.
using namespace Gamelist_Manager.Classes.Helpers
using namespace Gamelist_Manager.Models
using namespace System.Collections.Generic

param([string]$AssemblyPath = (Join-Path $PSScriptRoot '..' 'bin' 'Release' 'net10.0' 'Gamelist_Manager.dll'))

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$client = [Net.Http.HttpClient]::new()
$checks = 0

function Assert-EmuMovieMatch {
    param([string]$Rom, [string]$Title, [List[string]]$Files, [string]$Expected)
    $parameters = [ScraperParameters]::new()
    $parameters.RomFileName = "$Rom.zip"
    $parameters.RomName = $Title
    $parameters.ElementsToScrape = @('video')
    $parameters.VideoSource = 'Video'
    $parameters.EmuMoviesMediaLists['Video'] = $Files
    $row = [ScraperParametersHelper]::Clone($parameters)
    if (![object]::ReferenceEquals($row.EmuMoviesMediaLists['Video'], $Files) -or
        [object]::ReferenceEquals($row.EmuMoviesMediaLists, $parameters.EmuMoviesMediaLists)) {
        throw 'Clones must share the list while keeping their own dictionary.'
    }

    $result = $api.ScrapeEmuMoviesAsync($row, $row.EmuMoviesMediaLists)
    $media = $result.Item2.Media
    if (!$result.Item1 -or $media.Count -gt 1) { throw "Unexpected scrape result for $Rom" }
    $actual = if ($media.Count) { [Uri]::UnescapeDataString(($media[0].Url -split '&filename=', 2)[1]) } else { '' }
    if ($actual -cne $Expected) { throw "$Rom / $Title expected [$Expected], got [$actual]" }
    $script:checks++
}

try {
    $api = [Activator]::CreateInstance($assembly.GetType('Gamelist_Manager.Classes.Api.API_EmuMovies'), $client)
    Assert-EmuMovieMatch 'Sonic_the_Hedgehog_2' 'Sonic the Hedgehog 2' @('Sonic_the_Hedgehog.png','Sonic_the_Hedgehog_2 (USA).png') 'Sonic_the_Hedgehog_2 (USA).png'
    Assert-EmuMovieMatch 'Sonic_the_Hedgehog_2' 'Sonic the Hedgehog 2' @('Sonic_the_Hedgehog.png') ''
    Assert-EmuMovieMatch 'Dr. Mario (USA)' 'Dr. Mario' @('Dr. Mario (Europe).png') 'Dr. Mario (Europe).png'
    Assert-EmuMovieMatch 'Super Mario Bros. 3 (USA)' 'Super Mario Bros. 3' @('Super Mario Bros. 2 (World).png','Super Mario Bros. 3 (World).png') 'Super Mario Bros. 3 (World).png'
    Assert-EmuMovieMatch 'The Dig' 'The Dig' @('The Dig (USA).mp4') 'The Dig (USA).mp4'
    Assert-EmuMovieMatch 'Mega Man X (USA)' 'Mega Man X' @('Mega Man 10 (USA).mp4') ''
    Assert-EmuMovieMatch 'Mega Man 10' 'Mega Man 10' @('Mega Man X (USA).mp4') ''
    Assert-EmuMovieMatch 'mmx' 'Mega Man X' @('Mega Man 10 (USA).mp4','Mega Man X (Europe).mp4') 'Mega Man X (Europe).mp4'
    Assert-EmuMovieMatch 'Pokemon Stadium II (USA)' 'Pokemon Stadium II' @('Pokémon Stadium 2.png') 'Pokémon Stadium 2.png'
    Assert-EmuMovieMatch 'FF7' 'Final Fantasy VII' @('Final Fantasy 7 (World).mp4') 'Final Fantasy 7 (World).mp4'
    Assert-EmuMovieMatch 'zelda' 'Legend of Zelda, The' @('The Legend of Zelda (USA).mp4') 'The Legend of Zelda (USA).mp4'
    Assert-EmuMovieMatch 'sf2' 'Street Fighter II' @('SF2.mp4','Street Fighter II.mp4') 'SF2.mp4'
    Assert-EmuMovieMatch 'street_fighter_ii' 'Alternate Title' @('Street Fighter II (USA).mp4','Alternate Title.mp4') 'Alternate Title.mp4'
    Assert-EmuMovieMatch 'Game II' 'Other Game' @('Game 2.mp4','Other Game (USA).mp4') 'Other Game (USA).mp4'
    Assert-EmuMovieMatch 'Demo' 'Demo' @('Demo (Japan).png','Demo (USA).png') ''
    Assert-EmuMovieMatch 'Demo' 'Demo' @('Demo (USA).png','Demo (Japan).png') ''
    Assert-EmuMovieMatch 'Demo (Japan)' 'Demo' @('Demo (USA).png','Demo (Japan).png') 'Demo (Japan).png'
    Assert-EmuMovieMatch 'Dr_Mario (USA)' 'Dr Mario' @('Dr. Mario (USA).png','Dr. Mario (Japan).png') 'Dr. Mario (USA).png'
    Assert-EmuMovieMatch 'Demo' 'Demo' @('Demo (USA).png','Demo (USA).png') 'Demo (USA).png'
    Assert-EmuMovieMatch '!!!' '???' @('---.png') ''
    Assert-EmuMovieMatch 'Unknown' 'Unknown' @() ''

    # Exercise both sides of the parallel threshold and multiple searches per list.
    foreach ($size in 2000, 2001, 5000) {
        $files = [List[string]]::new()
        for ($i = 0; $i -lt $size - 2; $i++) { $files.Add("Dr. Test Game $i (USA).mp4") }
        $files.Add('Tie (Japan).mp4')
        $files.Add('Tie (Europe).mp4')
        Assert-EmuMovieMatch 'Tie' 'Tie' $files ''
        foreach ($i in 0..99) {
            Assert-EmuMovieMatch "Dr._Test_Game_$i (Europe)" "Test $i" $files "Dr. Test Game $i (USA).mp4"
        }
        [EmuMoviesTextSearchHelper]::ClearCache($files)
        Assert-EmuMovieMatch 'Dr Test Game 0' 'Test' $files 'Dr. Test Game 0 (USA).mp4'
    }

    Write-Output "PASS - $checks offline EmuMovies matching and clone checks"
}
finally {
    $client.Dispose()
}
