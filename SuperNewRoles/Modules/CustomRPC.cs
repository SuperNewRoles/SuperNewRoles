using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using Hazel;
using InnerNet;
using SuperNewRoles.CustomObject;
using SuperNewRoles.Modules.Compatibility;
using SuperNewRoles.Patches;
using SuperNewRoles.Roles;
using SuperNewRoles.Roles.Ability;
using UnityEngine;

namespace SuperNewRoles.Modules;

// Attribute for marking RPC methods
[AttributeUsage(AttributeTargets.Method)]
public class CustomRPCAttribute : Attribute
{
    public bool OnlyOtherPlayer { get; }
    public bool HostOnly { get; set; }
    /// <summary>
    /// 本人の分だけを報告するRPC用。受信時に第1引数のExPlayerControlと、
    /// RPCを受け取ったPlayerControl（送信側が指定したNetId）との不一致を拒否する。
    /// 通信相手の認証や報告内容の正しさまでは保証しない。
    /// </summary>
    public bool RequireSenderAsFirstArgument { get; set; }
    public CustomRPCAttribute(bool onlyOtherPlayer = false)
    {
        OnlyOtherPlayer = onlyOtherPlayer;
    }
}

// ビルド時の加工済みメソッドを識別し、Harmonyとの二重適用を防ぐ。
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class WovenRpcAttribute : Attribute
{
    public int Id { get; }
    public int Version { get; }
    public WovenRpcAttribute(int id, int version) { Id = id; Version = version; }
}

public interface ICustomRpcObject
{
    void Serialize(MessageWriter writer);
    void Deserialize(MessageReader reader);
}

public static class CustomRpcExts
{
    /*[CustomRPC(onlyOtherPlayer: true)]
    public static void RpcApplyDeadBodyImpulse(byte parentId, float impulseX, float impulseY)
    {
        foreach (DeadBody deadBody in UnityEngine.Object.FindObjectsOfType<DeadBody>())
        {
            if (deadBody.ParentId == parentId)
            {
                // 小さなキックオフセットを適用
                deadBody.transform.position += new UnityEngine.Vector3(impulseX, impulseY, 0f);
                break;
            }
        }
    }*/
}
/// <summary>
/// カスタムRPCを管理するクラス
/// </summary>
public static class CustomRPCManager
{

    /// <summary>
    /// RPC メソッドを保存するディクショナリ
    /// </summary>
    public static Dictionary<int, MethodInfo> RpcMethods = new();
    /// <summary>
    /// RPC メソッドを保存するディクショナリ
    /// </summary>
    public static Dictionary<string, int> RpcMethodIds = new();
    /// <summary>
    /// キャッシュ用：メソッドからRPC IDを高速取得
    /// </summary>
    private static Dictionary<MethodBase, int> RpcIdsByMethod = new();
    /// <summary>
    /// キャッシュ用：メソッドからOnlyOtherPlayerフラグを高速取得
    /// </summary>
    private static Dictionary<MethodBase, bool> OnlyOtherFlagsByMethod = new();
    /// <summary>
    /// キャッシュ用：メソッドからパラメータ型配列を高速取得
    /// </summary>
    private static Dictionary<MethodBase, Type[]> ParamTypesByMethod = new();
    /// <summary>
    /// キャッシュ用：インスタンスメソッドかどうか
    /// </summary>
    private static HashSet<MethodBase> InstanceMethodSet = new();
    private static readonly HashSet<MethodBase> HostOnlyMethods = new();
    private static readonly HashSet<MethodBase> SenderCheckedMethods = new();

    private const byte SNRBaseRpcId = byte.MaxValue - 1;
    /// <summary>
    /// SuperNewRoles専用のRPC識別子
    /// </summary>
    private const byte SNRRpcId = SNRBaseRpcId;
    /// <summary>
    /// バージョン同期用のRPC識別子
    /// </summary>
    public const byte SNRSyncVersionRpc = SNRBaseRpcId - 1;
    /// <summary>
    /// ネットワーク移動用のRPC識別子
    /// </summary>
    public const byte SNRNetworkTransformRpc = SNRBaseRpcId - 2;
    /// <summary>
    /// 受信した RPC の元メソッド。
    ///
    /// 受信処理では元メソッドを reflection 経由で呼び出すため、
    /// その呼び出しに入った Harmony prefix だけが送信を抑止する必要があります。
    /// RPC 全体で共有する bool にすると、別の RPC の送信まで誤って抑止されます。
    /// </summary>
    [ThreadStatic]
    private static MethodBase? ReceivedRpcMethod;
    private static volatile bool WovenRpcEnabled;

    internal static void ActivateWovenRpc() => WovenRpcEnabled = true;

    /// <summary>
    /// Writeメソッドの型ごとの処理をキャッシュする辞書
    /// </summary>
    private static readonly Dictionary<Type, Action<MessageWriter, object>> WriteActions = new();
    /// <summary>
    /// ReadFromTypeメソッドの型ごとの処理をキャッシュする辞書
    /// </summary>
    private static readonly Dictionary<Type, Func<MessageReader, object>> ReadActions = new();

    /// <summary>
    /// メソッドのハッシュ値を生成
    /// </summary>
    /// <param name="method">ハッシュ値を生成するメソッド</param>
    /// <param name="attribute">CustomRPCAttribute</param>
    /// <returns>メソッドのハッシュ文字列</returns>
    private static string RpcHashGenerate(MethodInfo method)
    {
        return GetStableMethodSignature(method);
    }
    private static string RpcHashGenerate(MethodBase method)
    {
        return GetStableMethodSignature(method);
    }
    internal static string GetStableMethodSignature(MethodBase method)
    {
        return GetMethodFullName(method) + "(" + string.Join(",", method.GetParameters().Select(p => GetStableTypeName(p.ParameterType))) + ")";
    }
    internal static string GetStableTypeName(Type type)
    {
        if (type.IsByRef)
            return GetStableTypeName(type.GetElementType() ?? typeof(void)) + "&";
        if (type.IsPointer)
            return GetStableTypeName(type.GetElementType() ?? typeof(void)) + "*";
        if (type.IsArray)
        {
            string commas = new string(',', Math.Max(0, type.GetArrayRank() - 1));
            return GetStableTypeName(type.GetElementType() ?? typeof(void)) + "[" + commas + "]";
        }
        if (type.IsGenericParameter)
            return type.Name;
        if (type.IsGenericType)
        {
            string genericTypeName = GetStableNonGenericTypeName(type.GetGenericTypeDefinition());
            string genericArguments = string.Join(",", type.GetGenericArguments().Select(GetStableTypeName));
            return genericTypeName + "<" + genericArguments + ">";
        }
        return GetStableNonGenericTypeName(type);
    }
    private static string GetStableNonGenericTypeName(Type type)
    {
        if (type.IsNested && type.DeclaringType != null)
        {
            return GetStableNonGenericTypeName(type.DeclaringType) + "." + StripGenericArity(type.Name);
        }

        string fullName = type.FullName ?? type.Name;
        int genericArgsIndex = fullName.IndexOf('[');
        if (genericArgsIndex >= 0)
        {
            fullName = fullName.Substring(0, genericArgsIndex);
        }
        return StripGenericArity(fullName.Replace('+', '.'));
    }
    private static string StripGenericArity(string typeName)
    {
        int tickIndex = typeName.IndexOf('`');
        return tickIndex >= 0 ? typeName.Substring(0, tickIndex) : typeName;
    }
    public static int GetDeterministicRpcId(string rpcSignature) => RpcIdGenerate(rpcSignature);
    public static int GetDeterministicRpcId(MethodBase method) => RpcIdGenerate(RpcHashGenerate(method));
    private static int RpcIdGenerate(string rpcSignature)
    {
        const uint offset = 2166136261;
        const uint prime = 16777619;

        uint hash = offset;
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(rpcSignature);
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }

        return unchecked((int)hash);
    }

    /// <summary>
    /// 送信ログ。S{rpcId} {payload-base64}。payload は rpcId 以降のワイヤーバイト。
    /// </summary>
    internal static string FormatRpcSendLog(int rpcId, byte[] buffer, int offset, int count)
    {
        string prefix = "S" + rpcId.ToString(CultureInfo.InvariantCulture);
        if (buffer != null && offset >= 0 && count > 0 && count <= buffer.Length - offset)
            return prefix + " " + Convert.ToBase64String(buffer, offset, count);
        return prefix;
    }

    /// <summary>
    /// 受信した CustomRPC の rpcId ログ。R{rpcId}。
    /// </summary>
    internal static string FormatRpcReceiveLog(int rpcId)
    {
        return "R" + rpcId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 受信した vanilla / その他 callId ログ。C{callId}。
    /// </summary>
    internal static string FormatRpcCallIdLog(byte callId)
    {
        return "C" + callId.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 受信処理中の元メソッドかどうかを確認し、該当する場合だけ送信抑止状態を消費します。
    /// </summary>
    internal static bool TryConsumeReceivedRpc(MethodBase method)
    {
        if (!Equals(ReceivedRpcMethod, method))
            return false;

        ReceivedRpcMethod = null;
        return true;
    }

    private static string FormatRpcSendLogFromWriter(int rpcId, MessageWriter writer, int payloadStart)
    {
        int count = writer.Position - payloadStart;
        var buf = writer.Buffer;
        if (buf != null && payloadStart >= 0 && count > 0 && payloadStart <= buf.Length && count <= buf.Length - payloadStart)
        {
            byte[] payload = new byte[count];
            for (int i = 0; i < count; i++)
                payload[i] = buf[payloadStart + i];
            return FormatRpcSendLog(rpcId, payload, 0, count);
        }

        byte[] all = writer.ToByteArray(false);
        return FormatRpcSendLog(rpcId, all, payloadStart, count);
    }

    /// <summary>
    /// すべてのRPCメソッドを読み込み、登録する
    /// </summary>
    public static List<Action> Load()
    {
        // [CustomRPC] 付きメソッドだけを対象にハッシュする
        var methodsWithDetails = DiscoverRpcMethods(SuperNewRolesPlugin.Assembly)
            .Select(m => new
            {
                Method = m,
                Attribute = m.GetCustomAttribute<CustomRPCAttribute>()
            })
            .Where(m => m.Attribute != null)
            .Select(m => new
            {
                m.Method,
                m.Attribute,
                Hash = RpcHashGenerate(m.Method),
                ParamTypes = m.Method.GetParameters().Select(p => p.ParameterType).ToArray()
            })
            .OrderBy(m => m.Hash)
            .ToList();

        List<Action> tasks = new();

        SuperNewRoles.Logger.Info($"[Splash] Start loading {methodsWithDetails.Count} RPC methods");

        // シグネチャから決定的なIDを割り当て
        for (int i = 0; i < methodsWithDetails.Count; i++)
        {
            var methodDetail = methodsWithDetails[i];
            var method = methodDetail.Method;
            var attribute = methodDetail.Attribute;
            var hash = methodDetail.Hash; // 事前計算したハッシュ
            var paramTypes = methodDetail.ParamTypes; // 事前取得したパラメータ型
            int rpcId = RpcIdGenerate(hash);

            // staticメソッドはもちろん、AbilityBaseのインスタンスメソッドも許可
            if (!method.IsStatic && !typeof(AbilityBase).IsAssignableFrom(method.DeclaringType))
            {
                Logger.Error($"CustomRPC: {method.Name} is not static and not an AbilityBase instance method");
                continue;
            }

            if (RpcMethods.TryGetValue(rpcId, out var existingMethod))
            {
                string existingHash = RpcHashGenerate(existingMethod);
                if (existingHash != hash)
                {
                    throw new InvalidOperationException(
                        $"CustomRPC ID collision detected: {rpcId} maps to both {existingHash} and {hash}");
                }
            }
            SuperNewRoles.Logger.Info($"[Splash] Loading RPC method ({i + 1}/{methodsWithDetails.Count}): {method.Name}");
            var patch = RegisterRPC(method, attribute, rpcId, hash, paramTypes);
            if (patch != null)
                tasks.Add(patch);
        }
        SuperNewRoles.Logger.Info($"[Splash] Registered {RpcMethods.Count} RPC methods");
        return tasks;
    }

    internal static IEnumerable<MethodInfo> DiscoverRpcMethods(Assembly assembly)
    {
        // 継承元はその型を走査した際に登録する。同じRPCへの重複パッチも避ける。
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in assembly.GetTypes())
            foreach (var method in type.GetMethods(flags))
                if (method.IsDefined(typeof(CustomRPCAttribute), inherit: true))
                    yield return method;
    }


    /// <summary>
    /// RPCメソッドを登録し、送信用のメソッドに置き換える
    /// </summary>
    /// <param name="method">登録するメソッド</param>
    /// <param name="attribute">CustomRPCAttribute</param>
    /// <param name="id">RPC ID</param>
    /// <param name="hash">メソッドのハッシュ値</param>
    /// <param name="paramTypes">メソッドのパラメータ型配列</param>
    private static Action? RegisterRPC(MethodInfo method, CustomRPCAttribute attribute, int id, string hash, Type[] paramTypes)
    {
        // キャッシュにメソッド情報を登録
        RpcIdsByMethod[method] = id;
        OnlyOtherFlagsByMethod[method] = attribute.OnlyOtherPlayer;
        if (attribute.HostOnly) HostOnlyMethods.Add(method);
        if (attribute.RequireSenderAsFirstArgument) SenderCheckedMethods.Add(method);
        ParamTypesByMethod[method] = paramTypes; // 事前取得したパラメータ型を使用
        if (!method.IsStatic && typeof(AbilityBase).IsAssignableFrom(method.DeclaringType))
        {
            InstanceMethodSet.Add(method);
        }
        // RPC送信用の新しいメソッドを定義
        static bool NewMethod(object? __instance, object[] __args, MethodBase __originalMethod)
        {
            // 受信処理から呼ばれた元メソッド自身の再送だけを防ぐ。
            // 別の RPC の受信後や、受信処理中に発生した別 RPC は送信する。
            if (TryConsumeReceivedRpc(__originalMethod))
                return true;

            SendRpc(__originalMethod, __instance, __args);
            return !OnlyOtherFlagsByMethod[__originalMethod];
        }
        Logger.Info($"Registering RPC: {method.Name} {id} {hash}");

        var newHarmonyMethod = NewMethod;
        RpcMethods[id] = method;
        RpcMethodIds[hash] = id; // 事前計算したハッシュを使用

        var woven = method.GetCustomAttribute<WovenRpcAttribute>();
        if (woven != null)
        {
            if (woven.Version != 1 || woven.Id != id)
                throw new InvalidOperationException($"Invalid woven RPC metadata: {hash}");
            return null;
        }

        // メソッドの中身をRPCを送信するものに入れ替える
        return () => SuperNewRolesPlugin.Instance.Harmony.Patch(method, new HarmonyMethod(newHarmonyMethod.Method));
    }

    // Weaverが元のメソッド先頭から呼ぶ。受信時は元の本体を実行し、
    // 本体から別のRPCを呼んだ場合は従来どおり送信する。
    internal static bool ShouldExecuteWovenRpc(int id, object? instance, object[] args)
    {
        // 従来も起動時のパッチ適用前は元の本体が実行される。
        // 型初期化や登録より早い呼び出しを、未登録のRPC送信に変えない。
        if (!WovenRpcEnabled)
            return true;
        var method = RpcMethods[id];
        if (TryConsumeReceivedRpc(method))
            return true;
        SendRpc(method, instance, args);
        return !OnlyOtherFlagsByMethod[method];
    }

    /// <summary>
    /// 登録済み RPC の送信だけを行います。ローカルの元メソッドは呼び出しません。
    /// </summary>
    internal static void SendRpc(MethodBase method, object? instance, object[] args)
    {
        // RPC ID をキャッシュから取得
        var rpcId = RpcIdsByMethod[method];
        // RPC送信の準備
        int target = IsLobbyOptionReport(method) ? AmongUsClient.Instance.HostId : -1;
        var writer = AmongUsClient.Instance.StartRpcImmediately(PlayerControl.LocalPlayer.NetId, SNRRpcId, SendOption.Reliable, target);
        int payloadStart = writer.Position;
        writer.Write(rpcId);

        // インスタンスメソッドならインスタンスを送信
        if (instance != null && InstanceMethodSet.Contains(method))
        {
            writer.Write(instance, method.DeclaringType);
        }

        // 引数を書き込み
        var paramTypes = ParamTypesByMethod[method];
        for (int i = 0; i < args.Length; i++)
        {
            writer.Write(args[i], paramTypes[i]);
        }

        // RPC IDと既存引数を維持し、設定同期にだけ送信順を付加する。旧受信側は末尾を読み飛ばす。
        if (CustomOptionManager.IsOptionSync(method))
            writer.Write(CustomOptionManager.NextSyncRevision());

        // Finish 前にワイヤーバイトをスナップショット（rpcId から復元可能）
        Logger.Info(FormatRpcSendLogFromWriter(rpcId, writer, payloadStart));
        AmongUsClient.Instance.FinishRpcImmediately(writer);
    }

    private static bool IsLobbyOptionReport(MethodBase method) =>
        method.DeclaringType == typeof(LobbyOptionSync) && method.Name == nameof(LobbyOptionSync.RpcReportLobbyOptions);

    private static string GetMethodFullName(MethodInfo method)
    {
        string declaringTypeName = method.DeclaringType != null ? GetStableTypeName(method.DeclaringType) : "<UnknownType>";
        return declaringTypeName + "." + method.Name;
    }
    private static string GetMethodFullName(MethodBase method)
    {
        string declaringTypeName = method.DeclaringType != null ? GetStableTypeName(method.DeclaringType) : "<UnknownType>";
        return declaringTypeName + "." + method.Name;
    }
    /// <summary>
    /// RPC受信を処理するハーモニーパッチ
    /// </summary>
    [HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
    private static class HandleRpc
    {
        public static bool Prefix(PlayerControl __instance, byte callId, MessageReader reader)
        {
            switch (callId)
            {
                case (byte)RpcCalls.CheckSpore:
                    if (LevelImposterSupport.IsCustomMap)
                        return true;
                    FungleShipStatus fungleShipStatus = ShipStatus.Instance.TryCast<FungleShipStatus>();
                    if (fungleShipStatus != null)
                        break;
                    int mushroomId2 = reader.ReadPackedInt32();
                    Mushroom mushroomFromId = CustomSpores.GetMushroomFromId(mushroomId2);
                    __instance.CheckSporeTrigger(mushroomFromId);
                    return false;
                case (byte)RpcCalls.TriggerSpores:
                    if (LevelImposterSupport.IsCustomMap)
                        return true;
                    FungleShipStatus fungleShipStatus2 = ShipStatus.Instance.TryCast<FungleShipStatus>();
                    if (fungleShipStatus2 != null)
                        break;
                    int mushroomId = reader.ReadPackedInt32();
                    CustomSpores.TriggerSporesFromMushroom(mushroomId);
                    return false;
            }
            return true;
        }
        /// <summary>
        /// RPC受信後に呼び出されるメソッド
        /// </summary>
        public static void Postfix(PlayerControl __instance, byte callId, MessageReader reader)
        {
            // 移動RPCは出さない。SNR 本体は内側の rpcId だけを残す。
            if (callId != SNRNetworkTransformRpc && callId != SNRRpcId)
                Logger.Info(FormatRpcCallIdLog(callId));
            // SuperNewRoles専用のRPCの場合
            switch (callId)
            {
                case SNRRpcId:
                    try
                    {
                        int id = reader.ReadInt32();
                        Logger.Info(FormatRpcReceiveLog(id));
                        if (!RpcMethods.TryGetValue(id, out var method))
                        {
                            Logger.Warning($"Unknown RPC method ID: {id}");
                            return;
                        }

                        if (HostOnlyMethods.Contains(method) && (__instance == null ||
                            AmongUsClient.Instance == null || __instance.OwnerId != AmongUsClient.Instance.HostId))
                            return;

                        // プレイヤー接続状態をチェック
                        if (PlayerControl.LocalPlayer == null || PlayerControl.AllPlayerControls == null)
                        {
                            Logger.Warning("Player control not initialized, skipping RPC");
                            return;
                        }

                        // インスタンスメソッドならインスタンスを読み込む
                        object? instance = null;
                        if (InstanceMethodSet.Contains(method))
                        {
                            instance = reader.ReadFromType(method.DeclaringType);
                            if (instance == null)
                            {
                                Logger.Warning($"Failed to read instance for RPC method: {method.Name}");
                                return;
                            }
                        }

                        // パラメータを読み込み
                        var paramTypesRecv = ParamTypesByMethod[method];
                        var argsRecv = new object[paramTypesRecv.Length];
                        for (int i = 0; i < paramTypesRecv.Length; i++)
                        {
                            try
                            {
                                argsRecv[i] = reader.ReadFromType(paramTypesRecv[i]);
                            }
                            catch (Exception ex)
                            {
                                Logger.Error($"Failed to read parameter {i} for RPC {method.Name}: {ex.Message}\n{ex.StackTrace}");
                                return;
                            }
                        }

                        if (__instance == null) return;
                        if (IsLobbyOptionReport(method) &&
                            (argsRecv[0] is not int owner || owner != __instance.OwnerId ||
                             AmongUsClient.Instance?.GetClient(owner)?.Character != __instance))
                            return;
                        if (SenderCheckedMethods.Contains(method) &&
                            (argsRecv.Length == 0 || argsRecv[0] is not ExPlayerControl sender || sender.Player != __instance))
                            return;
                        if (CustomOptionManager.IsOptionSync(method) && reader.BytesRemaining != 0)
                        {
                            if (reader.BytesRemaining != sizeof(uint)) return;
                            CustomOptionManager.ReceiveOrderedSync(method, argsRecv, reader.ReadUInt32(), __instance.OwnerId);
                            return;
                        }
                        ReceivedRpcMethod = method;
                        try
                        {
                            Logger.Info($"Invoking RPC: {method.Name}");
                            method.Invoke(instance, argsRecv);
                        }
                        finally
                        {
                            // Harmony prefix が実行されない経路や、元メソッドが例外を投げる経路でも
                            // 次のローカル RPC に受信状態を持ち越さない。
                            ReceivedRpcMethod = null;
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Error processing CustomRPC: {ex.Message}\n{ex.StackTrace}\n{ex.InnerException}");
                        // エラーが発生してもゲームを続行できるようにする
                    }
                    break;
                case SNRSyncVersionRpc:
                    SyncVersion.ReceivedSyncVersion(__instance, reader);
                    break;
                case SNRNetworkTransformRpc:
                    ModdedNetworkTransform.ReceivedNetworkTransform(reader);
                    break;
            }
        }
    }

    /// <summary>
    /// オブジェクトをMessageWriterに書き込む拡張メソッド
    /// </summary>
    private static void Write(this MessageWriter writer, object obj, Type type)
    {
        if (obj != null && type.IsEnum)
        {
            var underlyingType = Enum.GetUnderlyingType(type);
            if (underlyingType == typeof(byte))
                writer.Write((byte)obj);
            else if (underlyingType == typeof(short))
                ModHelpers.Write(writer, (short)obj);
            else if (underlyingType == typeof(ushort))
                writer.Write((ushort)obj);
            else if (underlyingType == typeof(int))
                writer.Write((int)obj);
            else if (underlyingType == typeof(uint))
                writer.Write((uint)obj);
            else if (underlyingType == typeof(ulong))
                writer.Write((ulong)obj);
            else if (underlyingType == typeof(long))
                ModHelpers.Write(writer, (long)obj);
            else
                throw new Exception($"Unsupported enum underlying type: {underlyingType}");
            return;
        }

        if (WriteActions.TryGetValue(type, out var writeAction))
        {
            writeAction(writer, obj);
        }
        // AbilityBaseのインスタンスメソッドの場合
        else if (obj is AbilityBase abilityBase)
        {
            writer.Write(abilityBase.Player.PlayerId);
            writer.Write(abilityBase.AbilityId);
        }
        else if (obj is ICustomRpcObject customRpcObject) // ICustomRpcObject は WriteActions に登録しにくいので個別対応
        {
            customRpcObject.Serialize(writer);
        }
        else
        {
            // WriteActions にない型の場合は、従来の switch で処理（または例外）
            // ここでは例外を投げるか、フォールバックのロジックを実装するか選択
            // 今回は、事前に対応型を登録しておく方針なので、基本的にはここに来ない想定
            throw new Exception($"Unsupported type for Write: {type}");
        }
    }

    static CustomRPCManager() // 静的コンストラクタでWriteActionsとReadActionsを初期化
    {
        // WriteActionsの初期化 (既存のコード)
        // 基本型
        WriteActions[typeof(byte)] = (writer, val) => writer.Write((byte)val);
        WriteActions[typeof(int)] = (writer, val) => writer.Write((int)val);
        WriteActions[typeof(short)] = (writer, val) => ModHelpers.Write(writer, (short)val);
        WriteActions[typeof(ushort)] = (writer, val) => writer.Write((ushort)val);
        WriteActions[typeof(uint)] = (writer, val) => writer.Write((uint)val);
        WriteActions[typeof(ulong)] = (writer, val) => writer.Write((ulong)val);
        WriteActions[typeof(long)] = (writer, val) => ModHelpers.Write(writer, (long)val);
        WriteActions[typeof(float)] = (writer, val) => writer.Write((float)val);
        WriteActions[typeof(bool)] = (writer, val) => writer.Write((bool)val);
        WriteActions[typeof(string)] = (writer, val) => writer.Write((string)val);

        // リスト型
        WriteActions[typeof(List<string>)] = (writer, val) =>
        {
            var list = val as List<string>;
            writer.Write(list.Count);
            foreach (var s in list)
            {
                writer.Write(s);
            }
        };
        WriteActions[typeof(List<byte>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var byteList = val as List<byte>;
                writer.Write(byteList.Count);
                foreach (var b in byteList)
                {
                    writer.Write(b);
                }
            }
        };
        WriteActions[typeof(List<uint>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var uintList = val as List<uint>;
                writer.Write(uintList.Count);
                foreach (var u in uintList)
                {
                    writer.Write(u);
                }
            }
        };
        WriteActions[typeof(List<ExPlayerControl>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var exPcList = val as List<ExPlayerControl>;
                writer.Write(exPcList.Count);
                foreach (var exPlayerControl in exPcList)
                {
                    if (exPlayerControl == null)
                        writer.Write(byte.MaxValue);
                    else
                        writer.Write(exPlayerControl.PlayerId);
                }
            }
        };


        // 色
        WriteActions[typeof(Color)] = (writer, val) =>
        {
            var color = (Color)val;
            writer.Write(color.r);
            writer.Write(color.g);
            writer.Write(color.b);
            writer.Write(color.a);
        };
        WriteActions[typeof(Color32)] = (writer, val) =>
        {
            var color32 = (Color32)val;
            writer.Write(color32.r);
            writer.Write(color32.g);
            writer.Write(color32.b);
            writer.Write(color32.a);
        };

        // ゲームオブジェクト関連
        WriteActions[typeof(Vent)] = (writer, val) => writer.Write((byte)((Vent)val).Id);
        WriteActions[typeof(PlayerControl)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(byte.MaxValue);
            else
                writer.Write((val as PlayerControl)?.PlayerId ?? byte.MaxValue);
        };
        WriteActions[typeof(PlayerControl[])] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var pcArray = val as PlayerControl[];
                writer.Write(pcArray.Length);
                foreach (var playerControl in pcArray)
                {
                    if (playerControl == null)
                        writer.Write(byte.MaxValue);
                    else
                        writer.Write(playerControl.PlayerId);
                }
            }
        };
        WriteActions[typeof(ExPlayerControl)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(byte.MaxValue);
            else
                writer.Write((val as ExPlayerControl)?.PlayerId ?? byte.MaxValue);
        };
        WriteActions[typeof(ExPlayerControl[])] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var exPcArray = val as ExPlayerControl[];
                writer.Write(exPcArray.Length);
                foreach (var exPlayerControl in exPcArray)
                {
                    if (exPlayerControl == null)
                        writer.Write(byte.MaxValue);
                    else
                        writer.Write(exPlayerControl.PlayerId);
                }
            }
        };
        WriteActions[typeof(NetworkedPlayerInfo)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(byte.MaxValue);
            else
                writer.Write((val as NetworkedPlayerInfo)?.PlayerId ?? byte.MaxValue);
        };
        WriteActions[typeof(InnerNetObject)] = (writer, val) => // これは厳密にはサブクラスを捉えられない
        {
            if (val == null)
                writer.Write(uint.MaxValue);
            else
                writer.Write((val as InnerNetObject)?.NetId ?? uint.MaxValue);
        };

        WriteActions[typeof(AbilityBase)] = (writer, val) => // サブクラスはこれでは対応できない
        {
            var abilityBase = val as AbilityBase;
            if (val == null || abilityBase?.Player == null)
                writer.Write(byte.MaxValue);
            else
            {
                writer.Write(abilityBase.Player.PlayerId);
                writer.Write(abilityBase.AbilityId);
            }
        };

        // Vector
        WriteActions[typeof(Vector2)] = (writer, val) =>
        {
            if (val == null)
            {
                writer.Write(0f);
                writer.Write(0f);
            }
            else
            {
                Vector2 v2 = (Vector2)val;
                writer.Write(v2.x);
                writer.Write(v2.y);
            }
        };
        WriteActions[typeof(Vector3)] = (writer, val) =>
        {
            if (val == null)
            {
                writer.Write(0f);
                writer.Write(0f);
                writer.Write(0f);
            }
            else
            {
                Vector3 v3 = (Vector3)val;
                writer.Write(v3.x);
                writer.Write(v3.y);
                writer.Write(v3.z);
            }
        };
        WriteActions[typeof(Vector2[])] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var v2Array = val as Vector2[];
                writer.Write(v2Array.Length);
                foreach (var v in v2Array)
                {
                    writer.Write(v.x);
                    writer.Write(v.y);
                }
            }
        };
        WriteActions[typeof(Vector3[])] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var v3Array = val as Vector3[];
                writer.Write(v3Array.Length);
                foreach (var v in v3Array)
                {
                    writer.Write(v.x);
                    writer.Write(v.y);
                    writer.Write(v.z);
                }
            }
        };

        // Dictionary
        WriteActions[typeof(Dictionary<byte, byte>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<byte, byte>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value);
                }
            }
        };
        WriteActions[typeof(Dictionary<string, int>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<string, int>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value);
                }
            }
        };
        WriteActions[typeof(Dictionary<string, byte>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<string, byte>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value);
                }
            }
        };
        WriteActions[typeof(Dictionary<ushort, byte>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<ushort, byte>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value);
                }
            }
        };
        WriteActions[typeof(Dictionary<byte, (byte, int)>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<byte, (byte, int)>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value.Item1);
                    writer.Write(kvp.Value.Item2);
                }
            }
        };
        WriteActions[typeof(Dictionary<byte, (byte, int, int, int, int, int, int, int)>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<byte, (byte, int, int, int, int, int, int, int)>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value.Item1);
                    writer.Write(kvp.Value.Item2);
                    writer.Write(kvp.Value.Item3);
                    writer.Write(kvp.Value.Item4);
                    writer.Write(kvp.Value.Item5);
                    writer.Write(kvp.Value.Item6);
                    writer.Write(kvp.Value.Item7);
                    writer.Write(kvp.Value.Item8);
                }
            }
        };
        WriteActions[typeof(Dictionary<byte, float>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<byte, float>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value);
                }
            }
        };
        WriteActions[typeof(Dictionary<byte, bool>)] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var dict = val as Dictionary<byte, bool>;
                writer.Write(dict.Count);
                foreach (var kvp in dict)
                {
                    writer.Write(kvp.Key);
                    writer.Write(kvp.Value);
                }
            }
        };
        WriteActions[typeof(uint[])] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var uintArray = val as uint[];
                writer.Write(uintArray.Length);
                foreach (var u in uintArray)
                {
                    writer.Write(u);
                }
            }
        };
        WriteActions[typeof(ulong[])] = (writer, val) =>
        {
            if (val == null)
                writer.Write(0);
            else
            {
                var ulongArray = val as ulong[];
                writer.Write(ulongArray.Length);
                foreach (var ul in ulongArray)
                {
                    writer.Write(ul);
                }
            }
        };

        // ReadActionsの初期化
        ReadActions[typeof(byte)] = reader => reader.ReadByte();
        ReadActions[typeof(int)] = reader => reader.ReadInt32();
        ReadActions[typeof(short)] = reader => reader.ReadInt16();
        ReadActions[typeof(ushort)] = reader => reader.ReadUInt16();
        ReadActions[typeof(uint)] = reader => reader.ReadUInt32();
        ReadActions[typeof(ulong)] = reader => reader.ReadUInt64();
        ReadActions[typeof(float)] = reader => reader.ReadSingle();
        ReadActions[typeof(bool)] = reader => reader.ReadBoolean();
        ReadActions[typeof(string)] = reader => reader.ReadString();
        ReadActions[typeof(Vent)] = reader => VentCache.VentById(reader.ReadByte());
        ReadActions[typeof(List<string>)] = reader => ReadStringList(reader);
        ReadActions[typeof(PlayerControl)] = reader => (PlayerControl)ExPlayerControl.ById(reader.ReadByte());
        ReadActions[typeof(PlayerControl[])] = reader => ReadPlayerControlArray(reader);
        ReadActions[typeof(ExPlayerControl)] = reader => ExPlayerControl.ById(reader.ReadByte());
        ReadActions[typeof(ExPlayerControl[])] = reader => ReadExPlayerControlArray(reader);
        ReadActions[typeof(NetworkedPlayerInfo)] = reader => GameData.Instance.GetPlayerById(reader.ReadByte());
        ReadActions[typeof(RoleId)] = reader => (RoleId)reader.ReadInt32();
        ReadActions[typeof(Dictionary<string, string>)] = reader => ReadDictionary<string, string>(reader, r => r.ReadString(), r => r.ReadString());
        ReadActions[typeof(Dictionary<string, int>)] = reader => ReadDictionary<string, int>(reader, r => r.ReadString(), r => r.ReadInt32());
        ReadActions[typeof(Dictionary<byte, byte>)] = reader => ReadDictionary<byte, byte>(reader, r => r.ReadByte(), r => r.ReadByte());
        ReadActions[typeof(Dictionary<string, byte>)] = reader => ReadDictionary<string, byte>(reader, r => r.ReadString(), r => r.ReadByte());
        ReadActions[typeof(Dictionary<ushort, byte>)] = reader => ReadDictionary<ushort, byte>(reader, r => r.ReadUInt16(), r => r.ReadByte());
        ReadActions[typeof(Dictionary<byte, float>)] = reader => ReadDictionary<byte, float>(reader, r => r.ReadByte(), r => r.ReadSingle());
        ReadActions[typeof(Dictionary<byte, (byte, int)>)] = reader => ReadDictionaryWithTuple(reader);
        ReadActions[typeof(Dictionary<byte, (byte, int, int, int, int, int, int, int)>)] = reader => ReadDictionary<byte, (byte, int, int, int, int, int, int, int)>(reader, r => r.ReadByte(), r => (r.ReadByte(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
        ReadActions[typeof(Dictionary<byte, bool>)] = reader => ReadDictionary<byte, bool>(reader, r => r.ReadByte(), r => r.ReadBoolean());
        ReadActions[typeof(Color)] = reader => new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        ReadActions[typeof(Color32)] = reader => new Color32(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
        ReadActions[typeof(List<byte>)] = reader => ReadByteList(reader);
        ReadActions[typeof(List<uint>)] = reader => ReadUIntList(reader);
        ReadActions[typeof(List<ExPlayerControl>)] = reader => ReadExPlayerControlList(reader);
        ReadActions[typeof(Vector2)] = reader => new Vector2(reader.ReadSingle(), reader.ReadSingle());
        ReadActions[typeof(Vector3)] = reader => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        ReadActions[typeof(Vector2[])] = reader => ReadVector2Array(reader);
        ReadActions[typeof(Vector3[])] = reader => ReadVector3Array(reader);
        ReadActions[typeof(uint[])] = reader => ReadUIntArray(reader);
        ReadActions[typeof(ulong[])] = reader => ReadULongArray(reader);
        // IsSubclassOf(typeof(AbilityBase)) や typeof(ICustomRpcObject).IsAssignableFrom(t) は
        // ReadFromType メソッド内で個別処理
    }

    /// <summary>
    /// MessageReaderから指定された型のオブジェクトを読み取る拡張メソッド
    /// </summary>
    private static object ReadFromType(this MessageReader reader, Type type)
    {
        if (type.IsEnum)
        {
            var underlyingType = Enum.GetUnderlyingType(type);
            object value = underlyingType == typeof(byte) ? reader.ReadByte()
                         : underlyingType == typeof(short) ? reader.ReadInt16()
                         : underlyingType == typeof(ushort) ? reader.ReadUInt16()
                         : underlyingType == typeof(int) ? reader.ReadInt32()
                         : underlyingType == typeof(uint) ? reader.ReadUInt32()
                         : underlyingType == typeof(ulong) ? reader.ReadUInt64()
                         : underlyingType == typeof(long) ? reader.ReadInt64()
                         : throw new Exception($"Unsupported enum underlying type: {underlyingType}");
            return Enum.ToObject(type, value);
        }

        if (ReadActions.TryGetValue(type, out var readAction))
        {
            return readAction(reader);
        }
        // ReadActions にない型や特殊な処理が必要な型 (サブクラス、インターフェース)
        else if (type.IsSubclassOf(typeof(AbilityBase)))
        {
            return ReadAbilityBase(reader);
        }
        else if (typeof(ICustomRpcObject).IsAssignableFrom(type))
        {
            return ReadCustomRpcObject(reader, type);
        }
        else
        {
            throw new Exception($"Invalid type for ReadFromType: {type}");
        }
    }
    /// <summary>
    /// AbilityBaseを読み取るヘルパーメソッド
    /// </summary>
    private static object ReadAbilityBase(MessageReader reader)
    {
        byte playerId = reader.ReadByte();
        if (playerId == byte.MaxValue) return null;
        ulong abilityId = reader.ReadUInt64();
        ExPlayerControl exPlayer = ExPlayerControl.ById(playerId);
        if (exPlayer == null) return null;
        return exPlayer.GetAbility(abilityId);
    }
    /// <summary>
    /// Dictionary を読み取るヘルパーメソッド
    /// </summary>
    private static Dictionary<TKey, TValue> ReadDictionary<TKey, TValue>(
        MessageReader reader,
        Func<MessageReader, TKey> keyReader,
        Func<MessageReader, TValue> valueReader)
    {
        int count = reader.ReadInt32();
        var dict = new Dictionary<TKey, TValue>();
        for (int i = 0; i < count; i++)
        {
            var key = keyReader(reader);
            var value = valueReader(reader);
            dict[key] = value;
        }
        return dict;
    }

    /// <summary>
    /// タプルを含むDictionaryを読み取るヘルパーメソッド
    /// </summary>
    private static Dictionary<byte, (byte, int)> ReadDictionaryWithTuple(MessageReader reader)
    {
        int count = reader.ReadInt32();
        var dict = new Dictionary<byte, (byte, int)>();
        for (int i = 0; i < count; i++)
        {
            byte key = reader.ReadByte();
            byte tupleItem1 = reader.ReadByte();
            int tupleItem2 = reader.ReadInt32();
            dict[key] = (tupleItem1, tupleItem2);
        }
        return dict;
    }
    private static List<string> ReadStringList(MessageReader reader)
    {
        int count = reader.ReadInt32();
        var list = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(reader.ReadString());
        }
        return list;
    }

    /// <summary>
    /// PlayerControlの配列を読み取る
    /// </summary>
    private static PlayerControl[] ReadPlayerControlArray(MessageReader reader)
    {
        int length = reader.ReadInt32();
        PlayerControl[] array = new PlayerControl[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = (PlayerControl)ExPlayerControl.ById(reader.ReadByte());
        }
        return array;
    }

    /// <summary>
    /// ExPlayerControlの配列を読み取る
    /// </summary>
    private static ExPlayerControl[] ReadExPlayerControlArray(MessageReader reader)
    {
        int length = reader.ReadInt32();
        ExPlayerControl[] array = new ExPlayerControl[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = ExPlayerControl.ById(reader.ReadByte());
        }
        return array;
    }

    /// <summary>
    /// List<ExPlayerControl>を読み取る
    /// </summary>
    private static List<ExPlayerControl> ReadExPlayerControlList(MessageReader reader)
    {
        int count = reader.ReadInt32();
        List<ExPlayerControl> list = new(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(ExPlayerControl.ById(reader.ReadByte()));
        }
        return list;
    }

    /// <summary>
    /// List<byte>を読み取る
    /// </summary>
    private static List<byte> ReadByteList(MessageReader reader)
    {
        int count = reader.ReadInt32();
        List<byte> list = new List<byte>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(reader.ReadByte());
        }
        return list;
    }

    /// <summary>
    /// List<uint>を読み取る
    /// </summary>
    private static List<uint> ReadUIntList(MessageReader reader)
    {
        int count = reader.ReadInt32();
        List<uint> list = new List<uint>(count);
        for (int i = 0; i < count; i++)
        {
            list.Add(reader.ReadUInt32());
        }
        return list;
    }

    // Vector2[]を読み取るヘルパーメソッド
    private static Vector2[] ReadVector2Array(MessageReader reader)
    {
        int length = reader.ReadInt32();
        Vector2[] array = new Vector2[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        }
        return array;
    }

    // Vector3[]を読み取るヘルパーメソッド
    private static Vector3[] ReadVector3Array(MessageReader reader)
    {
        int length = reader.ReadInt32();
        Vector3[] array = new Vector3[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }
        return array;
    }

    /// <summary>
    /// uint[]を読み取るヘルパーメソッド
    /// </summary>
    private static uint[] ReadUIntArray(MessageReader reader)
    {
        int length = reader.ReadInt32();
        uint[] array = new uint[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = reader.ReadUInt32();
        }
        return array;
    }

    /// <summary>
    /// ulong[]を読み取るヘルパーメソッド
    /// </summary>
    private static ulong[] ReadULongArray(MessageReader reader)
    {
        int length = reader.ReadInt32();
        ulong[] array = new ulong[length];
        for (int i = 0; i < length; i++)
        {
            array[i] = reader.ReadUInt64();
        }
        return array;
    }

    private static object ReadCustomRpcObject(MessageReader reader, Type type)
    {
        var obj = Activator.CreateInstance(type) as ICustomRpcObject;
        obj?.Deserialize(reader);
        return obj;
    }
}
