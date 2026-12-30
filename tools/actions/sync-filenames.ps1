<#
.SYNOPSIS
    Gives the selected files the same name, keeping each one's extension, for FastFind's right-click menu.

.DESCRIPTION
    FastFind right-click action (Settings > Right-click actions):
        Name:       Sync filenames...
        Applies to: *
        Program:    powershell.exe
        Arguments:  -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File "<this file>" {paths}

    Offers each selected file's name as a choice. Picking "1" for 1.doc and 2.xls leaves 1.doc and 1.xls.
    Nothing is renamed if any file would clash with another or with a file already there, and if a rename fails part
    way (a file open in another program, say) the ones already done are put back.

    -Name skips the dialog and uses that name, for running it from a script.
#>
# Without PositionalBinding off, the first path would be taken as -Name.
[CmdletBinding(PositionalBinding = $false)]
param([string]$Name, [Parameter(ValueFromRemainingArguments)][string[]]$Paths)

Add-Type -AssemblyName PresentationFramework

function Show-Message([string]$text, [string]$icon = 'Warning') {
    [System.Windows.MessageBox]::Show($text, 'Sync filenames', 'OK', $icon) | Out-Null
}

$files = @($Paths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | ForEach-Object { Get-Item -LiteralPath $_ })
if ($files.Count -lt 2) {
    Show-Message 'Select two or more files to give the same name.'
    exit
}

# A file such as ".gitignore" has no name before its extension, so it offers no choice.
$choices = @($files | ForEach-Object { $_.BaseName } | Where-Object { $_ } | Select-Object -Unique)
if ($choices.Count -lt 2) {
    Show-Message 'These files already share a name.' 'Information'
    exit
}

function Get-Problem([string]$name) {
    $targets = @{}
    foreach ($f in $files) {
        $target = Join-Path $f.DirectoryName ($name + $f.Extension)
        if ($targets.ContainsKey($target)) {
            return "$($targets[$target]) and $($f.Name) would both be called $name$($f.Extension)."
        }
        $targets[$target] = $f.Name
        $isSelected = $files | Where-Object { $_.FullName -eq $target }
        if (-not $isSelected -and (Test-Path -LiteralPath $target)) {
            return "$name$($f.Extension) already exists in $($f.DirectoryName)."
        }
    }
    return $null
}

function Rename-Files([string]$name) {
    $done = New-Object System.Collections.Generic.List[object]
    try {
        foreach ($f in $files) {
            $target = Join-Path $f.DirectoryName ($name + $f.Extension)
            if ($f.FullName -ceq $target) { continue }
            if ($f.FullName -eq $target) {
                # Only the case differs: go through a spare name, as some file systems treat that as "already exists".
                $spare = "$target.$([guid]::NewGuid().ToString('N')).tmp"
                [IO.File]::Move($f.FullName, $spare)
                [IO.File]::Move($spare, $target)
            }
            else { [IO.File]::Move($f.FullName, $target) }
            $done.Add(@($f.FullName, $target))
        }
        return $null
    }
    catch {
        $message = $_.Exception.Message
        for ($i = $done.Count - 1; $i -ge 0; $i--) {
            try { [IO.File]::Move($done[$i][1], $done[$i][0]) } catch { $message += "`n`nCould not put back $($done[$i][0]): $($_.Exception.Message)" }
        }
        return $message
    }
}

if ($Name) {
    $problem = Get-Problem $Name
    if ($problem) { Write-Error "$problem Nothing was renamed."; exit 1 }
    $failure = Rename-Files $Name
    if ($failure) { Write-Error "Could not rename: $failure"; exit 1 }
    exit
}

[xml]$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        Title="Sync filenames" SizeToContent="WidthAndHeight" MinWidth="340" MaxWidth="700"
        WindowStartupLocation="CenterScreen" ResizeMode="NoResize" Topmost="True" ShowInTaskbar="True">
  <StackPanel Margin="16">
    <TextBlock Text="Give every selected file the name:" Margin="0,0,0,10"/>
    <StackPanel Name="Choices"/>
    <Button Name="Cancel" Content="Cancel" IsCancel="True" HorizontalAlignment="Right" MinWidth="80" Padding="8,3" Margin="0,8,0,0"/>
  </StackPanel>
</Window>
'@
$window = [Windows.Markup.XamlReader]::Load((New-Object System.Xml.XmlNodeReader $xaml))
$panel = $window.FindName('Choices')
$window.FindName('Cancel').Add_Click({ $window.Close() })

foreach ($choice in $choices) {
    $content = New-Object System.Windows.Controls.StackPanel
    $title = New-Object System.Windows.Controls.TextBlock
    $title.Text = $choice
    $title.FontWeight = 'SemiBold'
    $title.TextTrimming = 'CharacterEllipsis'
    $detail = New-Object System.Windows.Controls.TextBlock
    $detail.Text = ($files | ForEach-Object { $choice + $_.Extension }) -join ',  '
    $detail.Opacity = 0.7
    $detail.TextTrimming = 'CharacterEllipsis'
    $content.Children.Add($title) | Out-Null
    $content.Children.Add($detail) | Out-Null

    $button = New-Object System.Windows.Controls.Button
    $button.Content = $content
    $button.Tag = $choice
    $button.HorizontalContentAlignment = 'Left'
    $button.Padding = '10,6'
    $button.Margin = '0,0,0,6'
    $button.Add_Click({
        param($sender)
        $name = [string]$sender.Tag
        $problem = Get-Problem $name
        if ($problem) { Show-Message "$problem`n`nNothing was renamed."; return }
        $failure = Rename-Files $name
        if ($failure) { Show-Message "Could not rename:`n$failure`n`nAny files already renamed were put back." 'Error'; return }
        $window.Close()
    })
    $panel.Children.Add($button) | Out-Null
}

$window.ShowDialog() | Out-Null
