namespace Hidano.FacialControl.Editor.Inspector.AdapterBindings
{
    /// <summary>
    /// Profile Variant (HID-540) の Adapter Binding 一覧で、base から来た binding のフィールド単位の上書きを扱う。
    /// <see cref="AdapterBindingsListView"/> に渡すと、base の binding は上書きしたフィールドだけ編集でき、
    /// 削除・並べ替え・Slug の変更ができなくなる。Variant だけの binding は通常どおり編集・削除できる。
    /// </summary>
    public interface IAdapterBindingOverrideContext
    {
        /// <summary>一覧の <paramref name="index"/> 番目（Slug が <paramref name="slug"/>）の binding が base から来たものなら true。</summary>
        bool IsInherited(int index, string slug);

        /// <summary>
        /// base の binding（<paramref name="slug"/>）にフィールドの上書きを付けられるとき true。
        /// Slug が空・base 内で重複している binding は、どれに当てる上書きか決められないので false（base のまま使う）。
        /// </summary>
        bool CanOverrideFields(string slug);

        /// <summary>base の binding（<paramref name="slug"/>）のフィールドを上書きしているとき true。</summary>
        bool IsFieldOverridden(string slug, string fieldName);

        /// <summary>
        /// base の binding（<paramref name="slug"/>）のフィールドの上書きを切り替える。
        /// 実装は合成し直して一覧を作り直す。
        /// </summary>
        void SetFieldOverridden(string slug, string fieldName, bool overridden);
    }
}
