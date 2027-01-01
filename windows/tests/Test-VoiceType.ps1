<#
  Автотест логики VoiceType.ps1. Запускается где угодно, где есть PowerShell 7,
  в том числе на Linux: функции достаются из скрипта разбором AST, а всё, что
  требует Windows (буфер обмена, SendKeys, окна, микрофон), подменяется заглушками.

  Что проверяется: чтение и миграция конфига, разбор всех способов запуска записи,
  состояние записи по сигналам триггера, поведение буфера обмена.
  Что НЕ проверяется: отрисовка окна настроек, сам клавиатурный хук и запись звука —
  это только на живой Windows.

  Запуск:  pwsh -File tests/Test-VoiceType.ps1
#>

$ErrorActionPreference = 'Stop'
$script:failed = 0
$script:passed = 0

function Check($name, $expected, $actual) {
    $e = if ($null -eq $expected) { '<null>' } else { [string]$expected }
    $a = if ($null -eq $actual) { '<null>' } else { [string]$actual }
    if ($e -ceq $a) {
        $script:passed++
        Write-Host ("  OK   {0}" -f $name)
    } else {
        $script:failed++
        Write-Host ("  ПРОВАЛ {0}`n         ждали: {1}`n         вышло: {2}" -f $name, $e, $a)
    }
}

# --- достаём функции из боевого скрипта -------------------------------------
$src = Join-Path (Split-Path -Parent $PSScriptRoot) 'VoiceType.ps1'
$tokens = $null; $errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($src, [ref]$tokens, [ref]$errors)
if ($errors.Count) { throw "VoiceType.ps1 не разбирается: $($errors[0].Message)" }
foreach ($fn in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $false)) {
    Invoke-Expression $fn.Extent.Text
}

# --- заглушки вместо Windows -------------------------------------------------
$script:clip = $null
$script:pasted = 0
$script:notes = @()
$script:calls = @()
function Get-Clip { $script:clip }
function Set-Clip($text) { $script:clip = $text }
function Send-Paste { $script:pasted++ }
function Focus-Target { }
function Notify($title, $text, $icon = 'Info') { $script:notes += $text }
function Start-Rec { $script:calls += 'start'; $script:state = 'rec' }
function Stop-Rec { $script:calls += 'stop';  $script:state = 'idle' }
function Cancel-Rec { $script:calls += 'cancel'; $script:state = 'idle' }

Write-Host "`n== Конфиг: чтение, значения по умолчанию, миграция =="
$legacy = '{"server":"https://voice.example.com","token":"t","hotkey":"Ctrl+Alt+Space"}' | ConvertFrom-Json
Check 'старый конфиг: hotkey читается'        'Ctrl+Alt+Space' (Prop $legacy 'hotkey' 'нет')
Check 'старый конфиг: trigger отсутствует'    '<null>'         (Prop $legacy 'trigger' $null)
Check 'значение по умолчанию подставляется'   'ru'             (Prop $legacy 'lang' 'ru')

$modern = '{"token":"t","trigger":{"type":"hold","key":"RCtrl","holdMinMs":150,"swallowKey":false},"autoPaste":false}' | ConvertFrom-Json
$trg = Prop $modern 'trigger' $null
Check 'новый конфиг: тип'                     'hold'  (Prop $trg 'type' 'combo')
Check 'новый конфиг: клавиша'                 'RCtrl' (Prop $trg 'key' '')
Check 'новый конфиг: минимум удержания'       '150'   ([int](Prop $trg 'holdMinMs' 200))
Check 'новый конфиг: глушить клавишу — нет'   'False' ([bool](Prop $trg 'swallowKey' $true))
Check 'новый конфиг: автовставка выключена'   'False' ([bool](Prop $modern 'autoPaste' $true))

$o = [pscustomobject]@{ a = 1 }
Set-Prop $o 'a' 2
Set-Prop $o 'b' 'новое'
Check 'Set-Prop меняет существующее поле'     '2'      $o.a
Check 'Set-Prop добавляет отсутствующее поле' 'новое'  $o.b

Write-Host "`n== Разбор клавиш =="
Check 'Ctrl — обе стороны'        '162,163' ((Key-Codes 'Ctrl') -join ',')
Check 'RCtrl — только правый'     '163'     ((Key-Codes 'RCtrl') -join ',')
Check 'CapsLock'                  '20'      ((Key-Codes 'CapsLock') -join ',')
Check 'Space'                     '32'      ((Key-Codes 'Space') -join ',')
Check 'F9'                        '120'     ((Key-Codes 'F9') -join ',')
Check 'буква D'                   '68'      ((Key-Codes 'd') -join ',')
Check 'модификатор Ctrl для проверки зажатия' '17' (Mod-Code 'Ctrl')
$combo = Parse-Combo 'Ctrl+Alt+Space'
Check 'сочетание: маска модификаторов (Alt+Ctrl)' '3'  $combo.mod
Check 'сочетание: код клавиши'                    '32' $combo.vk
try { Key-Codes 'Абырвалг'; Check 'неизвестная клавиша даёт ошибку' 'ошибка' 'тишина' }
catch { Check 'неизвестная клавиша даёт ошибку' 'ошибка' 'ошибка' }

Write-Host "`n== Сигналы триггера =="
$script:state = 'idle'; $script:calls = @()
On-Trigger 'TOGGLE'; Check 'двойное нажатие из покоя — старт'   'start' ($script:calls -join ',')
On-Trigger 'TOGGLE'; Check 'двойное нажатие на записи — стоп'   'start,stop' ($script:calls -join ',')

$script:state = 'idle'; $script:calls = @()
On-Trigger 'DOWN'; On-Trigger 'UP'
Check 'удержание: нажал — старт, отпустил — стоп' 'start,stop' ($script:calls -join ',')

$script:state = 'idle'; $script:calls = @()
On-Trigger 'DOWN'; On-Trigger 'CANCEL'
Check 'слишком короткое удержание — отмена без отправки' 'start,cancel' ($script:calls -join ',')

$script:state = 'busy'; $script:calls = @()
On-Trigger 'TOGGLE'; On-Trigger 'DOWN'; On-Trigger 'UP'
Check 'во время распознавания сигналы игнорируются' '' ($script:calls -join ',')

Write-Host "`n== Буфер обмена и вставка =="
$script:target = [IntPtr]::Zero
$script:clip = 'что-то своё'; $script:pasted = 0; $script:notes = @()
$script:autoPaste = $true; $script:keepClip = $true
Insert-Text 'распознанный текст'
Check 'текст попал в буфер'                        'распознанный текст' $script:clip
Check 'вставка отправлена'                         '1' $script:pasted
Check 'старый буфер НЕ возвращается (иначе Ctrl+V даст не то)' 'распознанный текст' $script:clip

$script:clip = 'что-то своё'; $script:pasted = 0
$script:autoPaste = $true; $script:keepClip = $false
Insert-Text 'вторая диктовка'
Check 'с включённым возвратом старый буфер восстановлен' 'что-то своё' $script:clip

$script:clip = $null; $script:pasted = 0; $script:notes = @()
$script:autoPaste = $false; $script:keepClip = $true
Insert-Text 'только в буфер'
Check 'автовставка выключена: в буфер положили'    'только в буфер' $script:clip
Check 'автовставка выключена: Ctrl+V не слался'    '0' $script:pasted
Check 'автовставка выключена: подсказка показана'  'Текст в буфере — нажмите Ctrl+V' ($script:notes -join ';')

Write-Host ("`nИтог: {0} успешно, {1} провалено" -f $script:passed, $script:failed)
exit ([int]($script:failed -gt 0))
