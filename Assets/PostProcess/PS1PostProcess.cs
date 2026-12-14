using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

[System.Serializable]
[VolumeComponentMenu("Post-processing/Custom/PS1")]
public sealed class PS1PostProcess :
    CustomPostProcessVolumeComponent, IPostProcessComponent
{
    public ClampedFloatParameter intensity =
        new ClampedFloatParameter(0f, 0f, 1f);

    public ClampedIntParameter resolutionX =
        new ClampedIntParameter(320, 64, 1920);

    public ClampedIntParameter resolutionY =
        new ClampedIntParameter(240, 64, 1080);

    public ClampedIntParameter colorBits =
        new ClampedIntParameter(5, 2, 8);

    public ClampedFloatParameter dithering =
        new ClampedFloatParameter(1f, 0f, 2f);

    private Material material;

    public bool IsActive()
        => material != null && intensity.value > 0f;

    public override CustomPostProcessInjectionPoint injectionPoint
        => CustomPostProcessInjectionPoint.AfterPostProcess;

    public override void Setup()
    {
        Shader shader = Shader.Find("Hidden/Custom/PS1");

        if (shader != null)
            material = CoreUtils.CreateEngineMaterial(shader);
    }

    public override void Render(
        CommandBuffer cmd,
        HDCamera camera,
        RTHandle source,
        RTHandle destination)
    {
        if (material == null)
            return;

        material.SetFloat("_Intensity", intensity.value);
        material.SetFloat("_ColorBits", colorBits.value);
        material.SetFloat("_Dithering", dithering.value);

        material.SetVector("_Resolution", new Vector4(
            resolutionX.value,
            resolutionY.value,
            0f, 0f
        ));

        material.SetTexture("_InputTexture", source);

        HDUtils.DrawFullScreen(cmd, material, destination);
    }

    public override void Cleanup()
    {
        CoreUtils.Destroy(material);
    }
}