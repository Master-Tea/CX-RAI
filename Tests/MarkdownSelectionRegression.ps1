param([switch]$VerifyMutations)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$sourcePath=Join-Path $root 'CX RAI/Helpers/MarkdownHelper.cs'
$source=[IO.File]::ReadAllText($sourcePath)
$view=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
if($view -notmatch 'context\?\.RichTextBlock\?\.SelectedText' -or $view -notmatch 'richTextBlock.SelectionChanged' -or $view -notmatch 'richTextBlock: richTextBlock'){throw 'Rich text selection must feed copy, quote and ask actions'}
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path ([IO.Path]::GetTempPath()) ('cx-markdown-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name,[string]$path,[bool]$expectPass){
 $exe=Join-Path $work ($name+'.exe')
 & $csc /nologo /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'MarkdownSelectionHarness.cs') (Join-Path $root 'CX RAI/Helpers/MathFormulaRenderer.cs') $path
 if($LASTEXITCODE){throw "Production Markdown harness compile failed: $name"}
 try{$ErrorActionPreference='Continue';$result=& $exe 2>&1;$code=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($code -eq 0) -ne $expectPass){throw "Markdown case $name failed: $result"}
 if($expectPass){$result}else{"PASS: caught Markdown mutation $name"}
}
Execute 'production' $sourcePath $true
if($VerifyMutations){
 foreach($mutation in @(
 @('one-owner-per-line','if (flow == null)','if (true)'),
 @('disable-selection','IsTextSelectionEnabled = true, HorizontalAlignment','IsTextSelectionEnabled = false, HorizontalAlignment'),
 @('lose-list-marker','if (prefix != null) paragraph.Inlines.Add(new Run { Text = prefix });',''),
 @('truncate-link','string label = link.Success ? link.Groups[1].Value : token;','string label = link.Success ? link.Groups[1].Value : token.Substring(1, token.Length - 2);')
 ,@('fitted-table-scroll','scroll.HorizontalScrollMode = overflow ? ScrollMode.Enabled : ScrollMode.Disabled;','scroll.HorizontalScrollMode = ScrollMode.Enabled;')
 ,@('stale-table-offset','scroll.ChangeView(0, null, null, true);','scroll.ChangeView(null, null, null, true);')
 ,@('table-rounding-drift','bool overflow = minimumWidth > width + 1;','bool overflow = minimumWidth > width;')
 ,@('drop-short-table-rows','!(delimited || partial)','!partial')
 ,@('stale-table-columns','definition.Width = columnWidth;','definition.Width = new GridLength(150);')
 )){
 $changed=$source.Replace($mutation[1],$mutation[2]);if($changed -ceq $source){throw 'Markdown mutation anchor missing'}
 $path=Join-Path $work ($mutation[0]+'.cs');[IO.File]::WriteAllText($path,$changed)
 Execute $mutation[0] $path $false
 }
}
