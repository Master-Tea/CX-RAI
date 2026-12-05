# 龙龙（Greeck）美术源文件

`gaze.png` 是用户认可的九方向原画。正面、左右侧、俯仰用原像素抠图，不重新生成脸；动作复用同图的头部。动作之间只对身体做光流补间，不能把两张脸混合。眨眼只改眼睑。`body-keys.png` 是围巾以下的挥爪、端杯、挺胸和跳落；`body-work.png` 是书写、打字与火焰。它们用 UMAPIs 的 `gpt-image-2.6-sunburst` 按相邻的三份提示词生成。早期整身试画不用于交付。

仓库根目录下可用 Pillow、NumPy、OpenCV 离线重新导出：

```text
python Tools/PrepareScarfDragon.py docs/design/scarf-dragon/gaze.png docs/design/scarf-dragon/body-keys.png docs/design/scarf-dragon/body-work.png CXRAIHelper/Assets/Dragon "CX RAI/Assets/PetStyles/dragon.png"
```

脸部遮罩和眼睑坐标针对这三张原始图集。若替换原画，须重新对齐围巾、下颌与眼睑，并检查 128 像素下的转头过渡。客户端无需 Python、API 地址或密钥，资源内嵌于桌面 Helper。
