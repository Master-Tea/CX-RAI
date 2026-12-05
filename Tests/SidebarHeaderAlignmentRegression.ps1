param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$path = Join-Path (Split-Path $PSScriptRoot -Parent) 'CX RAI/Views/MainPage.xaml'
$source = [IO.File]::ReadAllText($path)
function Verify([string]$text) {
    [xml]$doc = $text
    $ns = [Xml.XmlNamespaceManager]::new($doc.NameTable)
    $ns.AddNamespace('x', 'http://schemas.microsoft.com/winfx/2006/xaml')
    foreach ($name in @('FolderSectionChevron','PinnedSectionChevron','UncategorizedSectionChevron','CustomLocalSectionChevron')) {
        $arrow = $doc.SelectSingleNode("//*[@x:Name='$name']", $ns)
        $grid = $arrow.ParentNode
        $columns = @($grid.SelectSingleNode('*[local-name()="Grid.ColumnDefinitions"]').ChildNodes | Where-Object NodeType -EQ Element)
        if ($arrow.Width -ne '16' -or $columns[-1].Width -ne '16' -or [int]$arrow.GetAttribute('Grid.Column') -ne $columns.Count - 1) { throw "$name must own the same fixed-width trailing column" }
        $count = $grid.SelectSingleNode('*[local-name()="TextBlock" and contains(@x:Name,"CountText")]', $ns)
        if (!$count -or [int]$count.GetAttribute('Grid.Column') -ne $columns.Count - 2 -or $count.Margin -ne '0,0,8,0') { throw "$name count must sit immediately before its arrow" }
    }
    $folder = $doc.SelectSingleNode('//*[@x:Name="FolderSectionHeaderContent"]', $ns)
    $new = $doc.SelectSingleNode('//*[@x:Name="NewFolderButton"]', $ns)
    if ($new.ParentNode -ne $folder -or $new.GetAttribute('Grid.Column') -ne '2') { throw 'New-folder action must precede the count, not reserve space after the arrow' }
    $row = $folder.ParentNode
    if ($row.SelectSingleNode('*[local-name()="Grid.ColumnDefinitions"]')) { throw 'Folder header must not reserve an outer trailing action column' }
    $header = $doc.SelectSingleNode('//*[@x:Name="FolderSectionHeaderButton"]', $ns)
    if ($header.ParentNode -ne $row -or $header.HasChildNodes -or $folder.Margin -ne '4,3') { throw 'Folder header needs a full-row target behind its independent new-folder action' }
    $style = $doc.SelectSingleNode('//*[@x:Key="SidebarSectionHeaderStyle"]', $ns)
    foreach ($setting in @(@('MinHeight','38'),@('VerticalAlignment','Stretch'),@('HorizontalAlignment','Stretch'),@('Padding','4,4'))) {
        $setter = $style.SelectSingleNode('*[local-name()="Setter" and @Property="' + $setting[0] + '"]')
        if (!$setter -or $setter.Value -ne $setting[1]) { throw "Section headers need matching full-row targets: $($setting[0])" }
    }
    foreach ($name in @('FolderSectionHeaderButton','PinnedSectionHeader','UncategorizedSectionHeaderButton','CustomLocalSectionHeaderButton')) {
        $button = $doc.SelectSingleNode("//*[@x:Name='$name']", $ns)
        if ($button.Style -ne '{StaticResource SidebarSectionHeaderStyle}' -or $button.HasAttribute('Height') -or $button.HasAttribute('VerticalAlignment')) {
            throw "$name must use the shared hit-area style without shrinking it locally"
        }
    }
    $mdl2Header = $doc.SelectSingleNode('//*[local-name()="Button" and @Click="Mdl2Group_Click"]')
    $mdl2Add = $doc.SelectSingleNode('//*[local-name()="Button" and @Click="Mdl2NewFolder_Click"]')
    $mdl2More = $doc.SelectSingleNode('//*[local-name()="Button" and @Click="Mdl2FolderMore_Click"]')
    $mdl2Grid = $mdl2Add.ParentNode
    $mdl2Content = $mdl2Header.SelectSingleNode('*[local-name()="Grid"]')
    $mdl2Arrow = $mdl2Content.SelectSingleNode('*[local-name()="FontIcon" and @Glyph="{Binding Chevron}"]')
    $mdl2Count = $mdl2Content.SelectSingleNode('*[local-name()="TextBlock" and @Text="{Binding Count}"]')
    $mdl2Columns = @($mdl2Content.SelectNodes('*[local-name()="Grid.ColumnDefinitions"]/*'))
    if (!$mdl2Arrow -or $mdl2Columns[-1].Width -ne '20' -or
        [int]$mdl2Arrow.GetAttribute('Grid.Column') -ne $mdl2Columns.Count - 1 -or
        [int]$mdl2Count.GetAttribute('Grid.Column') -ne $mdl2Columns.Count - 2 -or
        $mdl2More.ParentNode -ne $mdl2Grid -or
        [int]$mdl2Add.GetAttribute('Grid.Column') -ge [int]$mdl2Count.GetAttribute('Grid.Column') -or
        [int]$mdl2More.GetAttribute('Grid.Column') -ge [int]$mdl2Count.GetAttribute('Grid.Column')) {
        throw 'MDL2 headers must keep independent add/more actions before the count and rightmost fixed-width arrow'
    }
    if ($mdl2Header.ParentNode -ne $mdl2Grid.ParentNode -or
        $mdl2Header.GetAttribute('AutomationProperties.Name') -ne '{Binding Title}' -or
        $mdl2Header.Tag -ne '{Binding}' -or $mdl2More.Tag -ne '{Binding Folder}') {
        throw 'MDL2 header needs an accessible full-row toggle behind its independent actions'
    }
    $title = $mdl2Content.SelectSingleNode('*[local-name()="TextBlock" and @Text="{Binding Title}"]')
    if (!$title -or $title.FontSize -ne '{Binding TitleFontSize}' -or $title.TextTrimming -ne 'CharacterEllipsis' -or
        $title.HasAttribute('Opacity') -or
        $mdl2Header.Padding -ne '12,8' -or $mdl2Header.HasAttribute('Height') -or $mdl2Header.HasAttribute('MinHeight') -or $mdl2Grid.ParentNode.HasAttribute('MinHeight')) {
        throw 'MDL2 toggle must retain its real native title grid and padding measurement without a forced row height'
    }
    foreach ($column in @(2,3)) {
        $space = $mdl2Content.SelectSingleNode('*[local-name()="Border" and @Grid.Column="' + $column + '"]')
        $action = if ($column -eq 2) { $mdl2Add } else { $mdl2More }
        if (!$space -or $space.Width -ne '40' -or $space.Visibility -ne $action.Visibility) { throw 'Native title grid must reserve only the visible independent action width' }
    }
    foreach ($visual in $mdl2Grid.SelectNodes('*[local-name()="TextBlock" or local-name()="FontIcon"]')) {
        if ($visual.IsHitTestVisible -ne 'False') { throw 'MDL2 header labels and arrow must let clicks reach the full-row toggle' }
    }
}
Verify $source
'PASS: both sidebar appearances keep actions before trailing counts/arrows, with accessible independent full-row toggles'
if ($VerifyMutations) {
    foreach ($mutation in @(
        @('narrow-folder-arrow', 'x:Name="FolderSectionChevron" Grid.Column="4" Width="16"', 'x:Name="FolderSectionChevron" Grid.Column="4" Width="12"'),
        @('trailing-folder-action', 'x:Name="NewFolderButton"', 'x:Name="MissingNewFolderButton"'),
        @('offset-folder-content', 'x:Name="FolderSectionHeaderContent" Margin="4,3"', 'x:Name="FolderSectionHeaderContent" Margin="4,3,36,3"'),
        @('short-header-hit-area', 'Property="MinHeight" Value="38"', 'Property="MinHeight" Value="12"'),
        @('non-stretched-header', 'Property="VerticalAlignment" Value="Stretch"', 'Property="VerticalAlignment" Value="Center"'),
        @('folder-without-shared-style', 'x:Name="FolderSectionHeaderButton"', 'x:Name="FolderSectionHeaderButton" Height="12"'),
        @('mdl2-add-after-arrow', '<Button Grid.Column="2" Visibility="{Binding AddVisibility}"', '<Button Grid.Column="6" Visibility="{Binding AddVisibility}"'),
        @('mdl2-arrow-before-add', '<FontIcon Grid.Column="5" Glyph="{Binding Chevron}"', '<FontIcon Grid.Column="1" Glyph="{Binding Chevron}"'),
        @('mdl2-empty-toggle', 'FontSize="{Binding TitleFontSize}" TextTrimming="CharacterEllipsis"', 'FontSize="{Binding TitleFontSize}" Opacity="0" TextTrimming="CharacterEllipsis"'),
        @('mdl2-inaccessible-toggle', 'AutomationProperties.Name="{Binding Title}"', 'AutomationProperties.Name=""'),
        @('mdl2-reserve-hidden-action', '<Border Grid.Column="2" Width="40" Visibility="{Binding AddVisibility}"', '<Border Grid.Column="2" Width="40" Visibility="Visible"')
    )) {
        $changed = $source.Replace($mutation[1], $mutation[2])
        if ($changed -ceq $source) { throw 'Alignment mutation anchor missing' }
        $caught = $false
        try { Verify $changed } catch { $caught = $true }
        if (!$caught) { throw "Missed alignment mutation $($mutation[0])" }
        "PASS: caught sidebar alignment mutation $($mutation[0])"
    }
}
