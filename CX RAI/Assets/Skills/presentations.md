# PPT 演示文稿：PPT Master
制作或修改 PPT/PPTX 时优先使用随应用交付的 hugohe3/ppt-master 完整技能资源。以清晰叙事、专业版式和可编辑交付为目标，先理解受众、用途与现有素材，再选择工作流。

1. 本端是 Windows/UWP。需要本机执行时先启用 Agent 模式并获得工作目录，使用 sandbox_exec（PowerShell）或 run_command（cmd.exe）。SKILL_DIR 是 read_skill 返回的真实绝对目录，不是输出目录；不要使用 /mnt 或假定存在 Bash。
2. SKILL_DIR 本身就是包含 scripts、references、workflows 的技能根目录，直接拼接相对路径，不要再取父目录。读取其中的 SKILL.md，按原技能要求运行 scripts/attribution_guard.py，然后读 workflows/routing.md，仅加载本次所选路线的说明。小型新建演示稿优先选择 Quick Generate；参考文档按需分段读取，不要把多份完整文档合并成一次命令输出。Windows 上按实际安装情况使用 python 或 py -3，不绕过上游归属检查。
3. Python 依赖仅安装所选路线需要的包，优先使用授权工作目录内的独立 venv。不要为一次任务安装全部可选依赖或改动全局环境。
4. 先确定内容结构与视觉方向，再制作页面。使用足够的留白、对齐、字号层级、配色和真实素材；图表应清楚表达数据，正文与关键形状应可编辑。遵循上游模板、图标和素材许可。
5. 交付前运行该路线的质量检查，能渲染时逐页检查并修正遮挡、溢出、低对比度和单调版式。只报告实际生成和检查过的文件；渲染工具缺失时说明未完成的视觉检查。
6. 最终 PPT 在 Windows 客户端用 `sandbox_exec.output_path` 声明，其他步骤不填写它；若制作已完成但尚未取得交付路径，使用 `copy_file(from=实际相对路径,to="shell:Downloads")`。回复引用本机确认的 `artifact_path`，不要把中间目录当作下载位置。

不要用旧的 create_artifact(format=pptx) 简单文字排版代替 PPT Master。Windows 10 Mobile 无命令执行，或依赖确实不可用时，应说明限制并提供适合当前环境的方案；用户明确只要简单提纲时按其要求处理。
