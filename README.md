# CapFitter / HoodieFitter

**帽子やフードを着用した際の髪の毛の貫通を直せるNDMFプラグイン。**

帽子からはみ出す髪を、円柱の位置・高さに合わせて変形します。帽子のオンオフに合わせて、髪の補正も切り替えられます。
フード対応は首くらいの高さまでの髪を想定して制作しています。それ以上長い髪はMA Mesh CutterやAAOで消すことを推奨します。

**[VCCに追加](https://rimelate.github.io/vpm-repos/)** · [操作ガイド](https://github.com/rimelate/CapFitter/blob/main/CapFitter-Guide.md) · [更新履歴](https://github.com/rimelate/CapFitter/blob/main/CHANGELOG.md) · [BOOTH](https://rimerime.booth.pm/items/8259564)

## 必要な環境

- Unity 2022.3
- VRChat SDK — Avatars
- **[Modular Avatar](https://modular-avatar.nadena.dev/ja)**（VCCから追加すると自動で入ります）

## インストール

1. [配布ページ](https://rimelate.github.io/vpm-repos/)を開き、**VCCに追加** をクリックします。
2. VCCでリポジトリの追加を承認します。
3. 使用するプロジェクトの管理画面で **CapFitter / HoodieFitter** を追加します。

<details>
<summary>ALCOMを使う場合・URLを手動で登録する場合</summary>

リポジトリの追加画面に、次のURLを貼り付けてください。

```text
https://rimelate.github.io/vpm-repos/index.json
```

</details>

BOOTH版（unitypackage・zip）も引き続き配布しています。

## はじめて使う

1. アバター直下に帽子を入れ、Modular Avatarなどで頭への追従を設定します。
2. 帽子のオブジェクトを右クリックし、`rimerime > CapFitter` を選びます。フードの場合は `rimerime > HoodieFitter` です。
3. 「対象メッシュ」に、補正したい髪のSkinnedMeshRendererを入れます。
4. 「サイズ調整」を押し、Scene上の円柱を帽子に合わせます。

詳しい使用方法は下記ドキュメントをご覧ください。

- [操作ガイド（CapFitter 1.3.4）](https://github.com/rimelate/CapFitter/blob/main/CapFitter-Guide.md)
- [CapFitter（Notion）](https://rimerime.notion.site/CapFitter-34c673c9ef0d8001bfe4cd125762ada0)
- [HoodieFitter（Notion）](https://rimerime.notion.site/HoodieFitter-371673c9ef0d80b58b70c3ef1e8aacc8)

## BOOTH版から移行する

1. 先にプロジェクトをバックアップしてください。
2. VCCでCapFitter / HoodieFitterを追加します。`Assets/rimerime/capfitter` にある旧版のスクリプトは自動で削除されます。
3. Unityを開き、帽子のCapFitter・HoodieFitterの設定がそのまま残っていることを確認します。

生成済みのアニメーションなどが入った `Assets/rimerime/capfitter/Generated` は削除しません。VPM版でも、生成するアセットは引き続きこのフォルダーに保存します。

## 知っておくこと

- 帽子の表示と髪の補正のオンオフは、「デフォルトで表示」「MAでメニュー作成」「自分でメニューを組む」から選べます。
- 髪が動かないときは、Inspectorの「動かないときの確認」から変形する頂点数を確認し、詳細ログを作成できます。

## 利用規約・お問い合わせ

- [利用規約](https://github.com/rimelate/CapFitter/blob/main/LICENSE.md) — BOOTH版と同じ規約です。二次配布・販売はできません
- [お問い合わせ（BOOTH）](https://rimerime.booth.pm/) — 「不具合かも？」と思われる問題を発見した場合は、早期修正のためにお気軽にお問い合わせください。使用バージョン、操作手順、詳細ログを添えていただけると助かります
