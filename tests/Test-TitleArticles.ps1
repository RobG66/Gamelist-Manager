#requires -Version 7.6
# Run in a fresh pwsh process after a Release build.
param([string]$AssemblyPath = (Join-Path $PSScriptRoot '..' 'bin' 'Release' 'net10.0' 'Gamelist_Manager.dll'))

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$articles = $assembly.GetType('Gamelist_Manager.Classes.Helpers.TitleArticles', $true)
$checks = 0

function Assert-ArticleMove {
    param([string]$Language, [string]$Name, [bool]$ToFront, [string]$Expected, [string]$Mode = "Both")
    $option = $articles::ForLanguage($Language) | Where-Object { $_.ToString().StartsWith($Mode) }
    $actual = $option.Move($Name, $ToFront)
    if ($actual -cne $Expected) { throw "For '$Name' ($Language) expected '$Expected', got '$actual'." }
    $script:checks++
}

function Test-ArticlePair {
    param([string]$Language, [string]$Front, [string]$End)
    Assert-ArticleMove $Language $Front $false $End
    Assert-ArticleMove $Language $End $true $Front
    Assert-ArticleMove $Language $End $false $End
}

Test-ArticlePair English 'The Legend of Zelda' 'Legend of Zelda, The'
Test-ArticlePair English '  THE Game  (USA) [Rev 1] {Demo} ' '  Game, THE  (USA) [Rev 1] {Demo} '
Test-ArticlePair English 'The Game (Disc 1 (USA))' 'Game, The (Disc 1 (USA))'
Test-ArticlePair English 'the Good, the Bad' 'Good, the Bad, the'
Test-ArticlePair French "L'Empire" "Empire, L'"
$quote = [char]0x2019
Test-ArticlePair Italian "L$($quote)Italia" "Italia, L$quote"
Test-ArticlePair French 'La La Land' 'La Land, La'
Test-ArticlePair Dutch "'t Spel" "Spel, 't"
Test-ArticlePair German 'Das Spiel' 'Spiel, Das'
Test-ArticlePair Portuguese 'Os Jogos' 'Jogos, Os'
Test-ArticlePair Spanish 'Los Juegos' 'Juegos, Los'
Test-ArticlePair Hungarian 'Az Alma' 'Alma, Az'
Test-ArticlePair Norwegian 'Det Store' 'Store, Det'
Test-ArticlePair Danish 'De To' 'To, De'
Test-ArticlePair Swedish 'Den Lilla' 'Lilla, Den'

foreach ($name in @('', '  ', 'The', 'The (USA)', 'Theatre of War', 'Die Hard', 'A', 'An', 'Another World', 'A-Team', 'Android Assault', 'Game, Theatre', 'The-Game')) {
    Assert-ArticleMove English $name $false $name
    Assert-ArticleMove English $name $true $name
}
Assert-ArticleMove English 'Game,The [USA]' $true 'The Game [USA]'
Test-ArticlePair English "A Bard's Tale (USA)" "Bard's Tale, A (USA)"
Test-ArticlePair English "An American Tail [Europe]" "American Tail, An [Europe]"
Test-ArticlePair English 'AN Adventure' 'Adventure, AN'
Test-ArticlePair Italian "Un'Avventura" "Avventura, Un'"
Test-ArticlePair French 'Une Histoire' 'Histoire, Une'
Test-ArticlePair Spanish 'Un Juego' 'Juego, Un'
Test-ArticlePair German 'Ein Spiel' 'Spiel, Ein'
Test-ArticlePair Hungarian 'Egy Alma' 'Alma, Egy'
Test-ArticlePair Swedish 'Ett Spel' 'Spel, Ett'
Test-ArticlePair Dutch 'Een Spel' 'Spel, Een'
Test-ArticlePair Norwegian 'Et Spill' 'Spill, Et'
Test-ArticlePair Danish 'Et Spil' 'Spil, Et'
Test-ArticlePair Portuguese 'Uma Aventura' 'Aventura, Uma'
Assert-ArticleMove English 'A Game' $false 'A Game' Definite
Assert-ArticleMove English 'Game, An' $true 'Game, An' Definite
Assert-ArticleMove English 'An Adventure' $false 'Adventure, An' Indefinite
Assert-ArticleMove English 'Game, A' $true 'A Game' Indefinite
Assert-ArticleMove English 'The Game' $false 'The Game' Indefinite
Assert-ArticleMove English 'Game, The' $true 'Game, The' Indefinite
Assert-ArticleMove English 'The Game' $false 'Game, The' Definite
Write-Host "$checks article checks passed."
