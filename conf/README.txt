本目录保存上次已确认的练习设置，三个工具启动时分别读取并自动创建：

arithmetic.ini：operation（运算类型）、level（级别）、range（范围）、operandCount（数量）。
scenario.ini：category（题目类别）、level（级别）、range（范围）。
pinyin.ini：randomOrder（是否随机抽取词语，True/False）。

数学设置按 Enter、鼠标点击选项或 Alt+数字确认后立即保存；方向键预览及取消不会保存。
配置位于程序目录，不依赖启动时的工作目录。关闭工具后可手工编辑，或删除对应 ini 恢复默认值。
缺失或不支持的字段使用默认值；范围仅支持 10、20、100，数量仅支持 3、4、5。
配置不保存题号、答案或答题记录。个人 ini 文件不纳入 Git，重新编译不会清除已有配置。
