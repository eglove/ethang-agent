using System.Reflection;
using System.Reflection.Emit;

namespace eThangAgent.Roslyn.ACL.Tests;

/// <summary>Emits the tiny assembly a collectible-context probe loads: one public type
///     <c>Probe</c> carrying a public <c>int A</c> property and a default constructor.
///     <para>A PROPERTY RATHER THAN A FIELD, because System.Text.Json serializes public
///     properties by default and the probe exists to exercise that default path - a field would
///     serialize as an empty object and measure nothing.</para>
///     <para>IT IS PERSISTED AND READ BACK AS A STREAM, because that is the only way a type
///     lands in a collectible AssemblyLoadContext. A RunAndCollect dynamic assembly is reported
///     with no load context at all, so a probe built from one cannot observe collectibility.
///     </para></summary>
internal static class ProbeAssembly
{
  /// <summary>The emitted assembly's PE image, positioned at 0 for reading.</summary>
  public static MemoryStream Stream()
  {
    PersistedAssemblyBuilder builder = new(new AssemblyName("Probe"), typeof(object).Assembly);
    ModuleBuilder module = builder.DefineDynamicModule("Probe");
    TypeBuilder type = module.DefineType("Probe", TypeAttributes.Public | TypeAttributes.Class);
    FieldBuilder backing = type.DefineField("_a", typeof(int), FieldAttributes.Private);
    PropertyBuilder property = type.DefineProperty("A", PropertyAttributes.None, typeof(int), null);

    MethodBuilder getter = type.DefineMethod("get_A",
        MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
        typeof(int), Type.EmptyTypes);
    ILGenerator get = getter.GetILGenerator();
    get.Emit(OpCodes.Ldarg_0);
    get.Emit(OpCodes.Ldfld, backing);
    get.Emit(OpCodes.Ret);

    MethodBuilder setter = type.DefineMethod("set_A",
        MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig,
        typeof(void), [typeof(int)]);
    ILGenerator set = setter.GetILGenerator();
    set.Emit(OpCodes.Ldarg_0);
    set.Emit(OpCodes.Ldarg_1);
    set.Emit(OpCodes.Stfld, backing);
    set.Emit(OpCodes.Ret);

    property.SetGetMethod(getter);
    property.SetSetMethod(setter);
    _ = type.DefineDefaultConstructor(MethodAttributes.Public);
    _ = type.CreateType();

    MemoryStream image = new();
    builder.Save(image);
    image.Position = 0;
    return image;
  }
}
