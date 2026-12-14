namespace PMI.WPHTool.Api.Services;

/// <summary>
/// 等价 com.wph.tool.span.SpanEnums 中本工程实际使用的枚举名（SpanEnums#getName 对全部使用的常量都返回枚举常量名）。
/// </summary>
public static class SpanNames
{
    public const string WaferInspect = "wafer_inspect";
    public const string RunWafer = "run_wafer";
    public const string LoadWaferToAligner = "load_wafer_to_aligner";
    public const string LoadWaferToStage = "load_wafer_to_stage";
    public const string LoadWaferToStageFromArm1 = "load_wafer_to_stage_from_arm1";
    public const string LoadWaferToArm1FromAligner = "load_wafer_to_arm1_from_aligner";
    public const string LoadWaferToArm2FromStage = "load_wafer_to_arm2_from_stage";
    public const string LoadWaferToStageFromAlignerAndUnloadWafer = "load_wafer_to_stage_from_aligner_and_unload_wafer";
    public const string MoveStageToTransition = "move_stage_to_transition";
    public const string UnloadWafer = "unload_wafer";
    public const string UnloadWaferToPortFromArm2 = "unload_wafer_to_port_from_arm2";
    public const string Alignment = "alignment";
    public const string AlignmentAf = "alignment_af";
    public const string LowAlignment = "low_alignment";
    public const string HighAlignment = "high_alignment";
    public const string Cow = "cow";
    public const string SetOptics = "set_optics";
    public const string Af = "af";
    public const string LightTrain = "light_train";
    public const string Run = "run";
    public const string GenerateLot = "generate_lot";
    public const string Wpp = "wpp";
    public const string InspectDefectUpload = "inspect_defect_upload";
    public const string DefectProcessing = "defect_processing";
    public const string Scan = "scan";
}
