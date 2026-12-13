using MiKiNuo.Mvi.Abstractions.DI;
using MiKiNuo.Mvi.Binding.ViewModel;
namespace MiKiNuo.Mvi.Samples.Avalonia.Features.CompositionDemo;
/// <summary>检索绑定模型：搜索框草稿与点击项参数来源明确。</summary>
[MviComponent]
public sealed partial class MedicineSearchViewModel : MviViewModelBase<MedicineSearchState, MedicineSearchIntent>
{
    /// <summary>获取或设置搜索框草稿，仅保存在本地输入缓冲。</summary>
    [MviBind]
    public partial string Text { get; set; }
    /// <summary>获取检索命令，自动匹配同名草稿。</summary>
    [MviCommand(typeof(MedicineSearchIntent.Search))]
    public partial IMviAsyncCommand SearchCommand { get; }
    /// <summary>获取选择命令，显式声明控件传入的点击项。</summary>
    [MviCommand(typeof(MedicineSearchIntent.Choose), PayloadType = typeof(string))]
    public partial IMviAsyncCommand ChooseCommand { get; }
}
/// <summary>明细绑定模型。</summary>
[MviComponent]
public sealed partial class MedicationDetailsViewModel : MviViewModelBase<MedicationDetailsState, SubmitMedicine> { }
/// <summary>工作区绑定模型。</summary>
[MviComponent(typeof(MedicationDetailsViewModel), typeof(MedicineSearchViewModel))]
public sealed partial class PrescriptionWorkspaceViewModel : MviViewModelBase<PrescriptionWorkspaceState, MedicineAdded> { }
