"""Share short editor labels without adding resources or runtime dependencies to games."""
import argparse
import json
from pathlib import Path
from textwrap import indent

ROOT = Path(__file__).resolve().parents[1]
LABELS = {
    "InterfaceLanguage": ("Interface language", "界面语言", "表示言語"),
    "Project": ("Project", "项目", "プロジェクト"),
    "ToolAvailable": ("Using the project tool", "正在使用项目工具", "プロジェクトツールを使用中"),
    "Setup": ("Project settings", "项目设置", "プロジェクト設定"),
    "CopyCommand": ("Copy command", "复制命令", "コマンドをコピー"),
    "OpenProject": ("Open project settings", "打开项目设置", "プロジェクト設定を開く"),
    "Data": ("Data directory", "数据目录", "データフォルダー"),
    "Generate": ("Generate accessors and catalogs", "生成访问器和语言包", "アクセサーとカタログを生成"),
    "OpenStudio": ("Open Studio", "打开 Studio", "Studio を開く"),
    "OpenInStudio": ("Open in Studio", "在 Studio 中打开", "Studio で開く"),
    "StopStudio": ("Stop Studio", "停止 Studio", "Studio を停止"),
    "Running": ("Running", "运行中", "起動中"),
    "Stopped": ("Stopped", "已停止", "停止中"),
    "Close": ("Close", "关闭", "閉じる"),
    "Message": ("Message", "消息", "メッセージ"),
    "TextKey": ("Text Key", "文本 Key", "テキストキー"),
    "ChooseKey": ("Choose key", "选择 Key", "キーを選択"),
    "AllKeys": ("All keys", "全部 Key", "すべてのキー"),
    "Recent": ("Recent", "最近使用", "最近使ったキー"),
    "Namespaces": ("Namespaces", "命名空间", "名前空間"),
    "Matches": ("Results", "搜索结果", "検索結果"),
    "Cancel": ("Cancel", "取消", "キャンセル"),
    "ClearBinding": ("Clear binding", "清除绑定", "バインドを解除"),
    "SearchHint": ("Search keys, source text or descriptions", "搜索 Key、原文或说明", "キー、原文、説明で検索"),
    "NoMatches": ("No matching messages", "未找到匹配的消息", "該当するメッセージがありません"),
    "Unknown": ("Message not found. Choose a new binding.", "消息不存在，请重新绑定。", "メッセージが見つかりません。選び直してください。"),
    "Reload": ("Reload", "重新加载", "再読み込み"),
    "RefreshHint": ("Refresh key hint", "更新 Key 提示", "キーヒントを更新"),
    "KeyHint": ("Key hint", "Key 提示", "キーヒント"),
    "CopyKey": ("Copy key", "复制 Key", "キーをコピー"),
    "Copied": ("Copied", "已复制", "コピーしました"),
    "Source": ("Source", "原文", "原文"),
    "Fonts": ("Fonts", "字体", "フォント"),
    "Preview": ("Preview", "预览", "プレビュー"),
    "PreviewLanguage": ("Preview language", "预览语言", "プレビュー言語"),
    "Retry": ("Retry", "重试", "再試行"),
    "Clear": ("Clear", "清空", "クリア"),
    "Select": ("Select", "选择", "選択"),
    "EmptySource": ("No messages yet. Choose New Message to create the first one.", "还没有消息。点击“新建”创建第一条消息。", "メッセージがありません。「新規」から最初のメッセージを作成してください。"),
    "MissingSources": ("Source data is missing. Check the data directory. Cached messages are unavailable.", "找不到原文数据，请检查数据目录。已停用缓存中的消息。", "原文データが見つかりません。データフォルダーを確認してください。キャッシュのメッセージは使用できません。"),
    "NewSource": ("New Message", "新建消息", "メッセージの新規作成"),
    "EditSource": ("Edit Source", "编辑原文", "原文を編集"),
    "New": ("New", "新建", "新規"),
    "Edit": ("Edit", "编辑", "編集"),
    "SourceText": ("Source text (MF2)", "原文（MF2）", "原文（MF2）"),
    "Description": ("Description", "说明", "説明"),
    "Parameters": ("Parameters", "参数", "引数"),
    "AddParameter": ("Add parameter", "添加参数", "引数を追加"),
    "ParameterName": ("Name", "名称", "名前"),
    "ParameterType": ("Type", "类型", "型"),
    "ParameterUsage": ("Usage", "用途", "用途"),
    "Examples": ("Examples", "示例", "使用例"),
    "EnumValues": ("Enum values", "枚举值", "列挙値"),
    "AddValue": ("Add value", "添加值", "値を追加"),
    "Remove": ("Remove", "移除", "削除"),
    "Create": ("Create", "创建", "作成"),
    "SaveSource": ("Save", "保存", "保存"),
    "Loading": ("Loading source…", "正在读取原文…", "原文を読み込み中…"),
    "Saving": ("Saving…", "正在保存…", "保存中…"),
    "Generating": ("Saved. Generating catalogs…", "已保存，正在生成语言包…", "保存済み。カタログを生成中…"),
    "SourceSaved": ("Saved and generated.", "已保存并生成。", "保存と生成が完了しました。"),
    "ChooseAfterCreate": ("Use the key picker to bind the new message.", "请通过 Key 选择器绑定新消息。", "キー選択画面から新しいメッセージを選んでください。"),
    "GenerationFailed": ("Source saved. Generation failed.", "原文已保存，生成失败。", "原文は保存されましたが、生成に失敗しました。"),
    "RetryGeneration": ("Retry generation", "重试生成", "生成を再試行"),
    "SourceUndo": ("Engine Undo cannot revert message files. Use Git to roll back.", "消息文件的修改不能用引擎撤销，请通过 Git 回退。", "メッセージファイルの変更はエディターで元に戻せません。Git で戻してください。"),
    "GeneratedSource": ("Read-only. Edit the upstream table and run locc message sync.", "只读。请修改上游数据表并运行 locc message sync。", "読み取り専用です。元のデータ表を編集し、locc message sync を実行してください。"),
    "LatestSource": ("Latest source on disk", "磁盘上的最新原文", "ディスク上の最新の原文"),
    "UseLatest": ("Load latest", "使用最新版本", "最新版を読み込む"),
    "KeepEdits": ("Keep my edits", "保留我的修改", "自分の変更を保持"),
    "ConflictHelp": ("Keeping your edits reapplies changed fields to this version. Review and save again.", "保留修改会将改过的字段应用到最新版本，请检查后再次保存。", "変更した項目を最新版に反映します。内容を確認してから再度保存してください。"),
    "DuplicateArgument": ("Duplicate parameter name", "参数名称重复", "引数名が重複しています"),
    "IntegerExample": ("Enter a signed 64-bit integer for", "请输入有符号的 64 位整数示例", "符号付き 64 ビット整数の例を入力してください"),
    "InvalidSourceResponse": ("Expected a locc source response. Check the CLI version.", "原文响应无效，请检查 CLI 版本。", "原文の応答が不正です。CLI のバージョンを確認してください。"),
    "ProjectChanged": ("The project changed. Reopen the editor for the correct project.", "项目已切换，请在正确的项目中重新打开编辑窗口。", "プロジェクトが変わりました。正しいプロジェクトで編集画面を開き直してください。"),
    "Discard": ("Discard changes", "放弃修改", "変更を破棄"),
    "DiscardQuestion": ("Discard unsaved changes?", "放弃未保存的修改？", "未保存の変更を破棄しますか？"),
}


def render(godot):
    members = [
        'internal static readonly string[] Languages = { "English", "简体中文", "日本語" };',
        "internal static int Language { get; set; }",
        """internal static string Text(string english, string chinese, string japanese)
{
    return Language switch
    {
        1 => chinese,
        2 => japanese,
        _ => english
    };
}"""
    ]
    for name, values in LABELS.items():
        if len(values) != 3 or not all(values):
            raise ValueError(f"Incomplete editor string: {name}")
        arguments = ", ".join(json.dumps(s, ensure_ascii=False) for s in values)
        members.append(f"internal static string {name} => Text({arguments});")
    body = "internal static class LocUi\n{\n" + indent("\n\n".join(members), "    ") + "\n}"
    header = "// <auto-generated/>\n// Regenerate with python3 tools/editor-labels.py.\n"
    if godot:
        text = header + "#if TOOLS\nnamespace Locc.Gdt;\n\n" + body + "\n#endif\n"
    else:
        text = header + "namespace Locc.Uni\n{\n" + indent(body, "    ") + "\n}\n"
    return text.encode("utf-8-sig")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    for engine in ("unity/com.locc.unity", "godot/addons/locc"):
        path = ROOT / engine / "Editor/LocUi.Generated.cs"
        output = render(engine.startswith("godot"))
        if not args.check:
            path.write_bytes(output)
        elif not path.is_file() or path.read_bytes() != output:
            raise SystemExit("Stale editor labels. Run python3 tools/editor-labels.py.")


if __name__ == "__main__":
    main()
