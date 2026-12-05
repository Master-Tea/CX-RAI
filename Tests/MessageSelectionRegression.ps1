param([switch]$VerifyMutations)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$sourcePath=Join-Path $root 'CX RAI/Helpers/MessageSelectionHost.cs'
$source=[IO.File]::ReadAllText($sourcePath)
$view=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
if($view -notmatch 'element is UserControl userControl' -or $view -notmatch 'EnableSelectionActions\(userContent, message, isAssistant, messageSelection\)' -or $view -notmatch 'context\?\.MessageSelection\?\.SelectedText'){throw 'Cross-table selection must bind logical children and feed copy, quote and ask'}
[xml]$xaml=[IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml'))
$ns=[Xml.XmlNamespaceManager]::new($xaml.NameTable)
$ns.AddNamespace('x','http://schemas.microsoft.com/winfx/2006/xaml')
$panel=$xaml.SelectSingleNode('//*[@x:Name="MessagePanel"]',$ns)
if($panel.ParentNode.LocalName -ne 'MessageSelectionHost' -or $panel.ParentNode.GetAttribute('Name','http://schemas.microsoft.com/winfx/2006/xaml') -ne 'ConversationSelection'){throw 'One coordinator must own the complete conversation'}
if($view -match 'new MessageSelectionHost\(rendered\)' -or $view -notmatch 'messageSelection = messageSelection \?\? ConversationSelection' -or [regex]::Matches($view,'Tag = MessageSelectionHost.ContentTag').Count -lt 2){throw 'User and assistant content must share conversation selection without nested capture owners'}
if([regex]::Match($view,'private static string GetSelectedText[\s\S]*?\n        \}').Value.Contains('.Trim(')){throw 'Copy must preserve exact selection whitespace'}
if(!$view.Contains('string text = ConversationSelection.CopyableText;') -or !$view.Contains('selectCopy.Click += CopyConversationMenuItem_Click;')){throw 'Touch/WP10 needs a reachable message-menu entry to the native character-range copy view'}
if([regex]::Matches($view,'ConversationSelection.RetainSelection\(_currentAiContainer\);').Count -ne [regex]::Matches($view,'MessagePanel.Children.Remove\(_currentAiContainer\);').Count){throw 'Every stream container removal must retain and detach its selected range first'}
$copy=$xaml.SelectSingleNode('//*[@x:Name="ConversationCopyTextBox"]',$ns)
if(!$copy -or $copy.IsReadOnly -ne 'True' -or $copy.AcceptsReturn -ne 'True'){throw 'Touch copy must use the OS selection handles in one readonly text owner'}
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc=Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work=Join-Path ([IO.Path]::GetTempPath()) ('cx-message-selection-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Execute([string]$name,[string]$path,[bool]$expected){
 $exe=Join-Path $work ($name+'.exe')
 & $csc /nologo /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'MessageSelectionHarness.cs') $path
 if($LASTEXITCODE){throw "Coordinator harness compile failed: $name"}
 try{$ErrorActionPreference='Continue';$result=& $exe 2>&1;$code=$LASTEXITCODE}finally{$ErrorActionPreference='Stop'}
 if(($code -eq 0) -ne $expected){throw "Coordinator case $name failed: $result"}
 if($expected){$result}else{"PASS: caught coordinator mutation $name"}
}
Execute 'production' $sourcePath $true
if($VerifyMutations){
 foreach($m in @(
 @('unloaded-usercontrol','if (user?.Content is DependencyObject userContent) { Collect(userContent, message, exportParts, formula); return; }',''),
 @('table-columns','? "\t" : "\n"','? "\n" : "\n"'),
 @('wrong-reverse','(forward ? anchor : focus)','(anchor)'),
 @('lost-release-endpoint','if (index >= 0) Apply(index, HitPosition(parts[index], point));',''),
 @('repeat-selection','if (AppliedStart == start.Offset && AppliedEnd == end.Offset) return;',''),
 @('child-capture-loss','if (!ReferenceEquals(args.OriginalSource, this)) return;',''),
 @('native-capture-handoff','parts[anchorIndex].Element.ReleasePointerCapture(args.Pointer);',''),
 @('legacy-copy-omitted','(exportParts != null || text.IsTextSelectionEnabled)','text.IsTextSelectionEnabled'),
 @('empty-paragraph-loss',"if (!first) output.Append('\n');","if (output.Length > 0) output.Append('\n');"),
 @('retired-owner-leak','parts.Clear();',''),
 @('focused-owner-only','if (SupportsHighlighting) Highlight(prefixLength, selectedText?.Length ?? 0);',''),
 @('structural-highlight-offset','StartIndex = start, Length = length','StartIndex = start + 2, Length = length'),
 @('native-selection-cache','internal string Text => selectedText;','internal string Text => NativeSelectedText;'),
 @('legacy-highlight-guard','if (SupportsHighlighting) Highlight(prefixLength, selectedText?.Length ?? 0);','Highlight(prefixLength, selectedText?.Length ?? 0);'),
 @('lost-formula-source','output.Append("$$").Append(part.Formula.Source).Append("$$");','output.Append(part.FullText);')
 )){
  $changed=$source.Replace($m[1],$m[2]);if($changed -ceq $source){throw "Mutation anchor missing: $($m[0])"}
  $path=Join-Path $work ($m[0]+'.cs');[IO.File]::WriteAllText($path,$changed)
  Execute $m[0] $path $false
 }
}
