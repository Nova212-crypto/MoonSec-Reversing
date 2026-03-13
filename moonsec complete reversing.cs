// UltimateMoonSecV3Deobfuscator.cs
using System.CommandLine;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonsecDeobfuscator;

class Program
{
    static async Task<int> Main(string[] args)
    {
        Console.WriteLine(@"
╔══════════════════════════════════════════════════════════════════════════╗
║  🌙 MOONSEC V3 ULTIMATE DEOBFUSCATOR - VM Analyzer & Reconstructor      ║
║  Extrait, désassemble la VM, et reconstruit le code source original     ║
║  Basé sur l'analyse approfondie de la machine virtuelle MoonSec V3      ║
║  Inclut un décompilateur Lua 5.1 complet et autonome                    ║
╚══════════════════════════════════════════════════════════════════════════╝
        ");

        var rootCommand = new RootCommand("MoonSec V3 Ultimate Deobfuscator");
        
        var inputOption = new Option<FileInfo>(
            new[] { "--input", "-i" },
            "Input Lua file path (obfuscated script)")
        { IsRequired = true };
        
        var outputOption = new Option<FileInfo>(
            new[] { "--output", "-o" },
            "Output file path (reconstructed Lua source)")
        { IsRequired = true };
        
        var prettyOption = new Option<bool>(
            new[] { "--pretty", "-p" },
            () => true,
            "Pretty print the output with proper indentation");
        
        var useInternalDecompilerOption = new Option<bool>(
            new[] { "--internal", "-n" },
            () => false,
            "Use internal decompiler instead of unluac (no Java required)");
        
        var keepBytecodeOption = new Option<bool>(
            new[] { "--keep-bytecode", "-k" },
            () => false,
            "Keep intermediate bytecode file");
        
        var devirtualizeCommand = new Command("devirtualize", "Devirtualize and reconstruct original source")
        {
            inputOption,
            outputOption,
            prettyOption,
            useInternalDecompilerOption,
            keepBytecodeOption
        };
        
        devirtualizeCommand.SetHandler(async (input, output, pretty, useInternal, keepBytecode) =>
        {
            var deobfuscator = new UltimateDeobfuscator();
            await deobfuscator.Devirtualize(input.FullName, output.FullName, pretty, useInternal, keepBytecode);
        }, inputOption, outputOption, prettyOption, useInternalDecompilerOption, keepBytecodeOption);
        
        rootCommand.AddCommand(devirtualizeCommand);
        
        return await rootCommand.InvokeAsync(args);
    }
}

#region Core Enums

public enum OpCode
{
    MOVE = 0, LOADK = 1, LOADBOOL = 2, LOADNIL = 3, GETUPVAL = 4,
    GETGLOBAL = 5, GETTABLE = 6, SETGLOBAL = 7, SETUPVAL = 8,
    SETTABLE = 9, NEWTABLE = 10, SELF = 11, ADD = 12, SUB = 13,
    MUL = 14, DIV = 15, MOD = 16, POW = 17, UNM = 18, NOT = 19,
    LEN = 20, CONCAT = 21, JMP = 22, EQ = 23, LT = 24, LE = 25,
    TEST = 26, TESTSET = 27, CALL = 28, TAILCALL = 29, RETURN = 30,
    FORLOOP = 31, FORPREP = 32, TFORLOOP = 33, SETLIST = 34,
    CLOSE = 35, CLOSURE = 36, VARARG = 37, UNKNOWN = 38
}

public enum ProtoStep
{
    INSTRUCTIONS, CONSTANTS, FUNCTIONS, NUMPARAMS,
    STRING_CONSTANT, NUMBER_CONSTANT, BOOLEAN_CONSTANT
}

#endregion

#region Bytecode Models (Version simplifiée pour Deserializer)

public abstract class Constant 
{ 
    public abstract string ToLuaString();
    public override string ToString() => ToLuaString();
}

public class StringConstant : Constant 
{ 
    public string Value; 
    public StringConstant(string v) => Value = v;
    public override string ToLuaString() => $"\"{EscapeString(Value)}\"";
    private string EscapeString(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
}

public class NumberConstant : Constant 
{ 
    public double Value; 
    public NumberConstant(double v) => Value = v;
    public override string ToLuaString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public class BooleanConstant : Constant 
{ 
    public bool Value; 
    public BooleanConstant(bool v) => Value = v;
    public override string ToLuaString() => Value ? "true" : "false";
}

public class NilConstant : Constant 
{ 
    public override string ToLuaString() => "nil";
}

public class Instruction
{
    public OpCode Opcode { get; set; } = OpCode.UNKNOWN;
    public int OpNum { get; set; }
    public int A { get; set; }
    public int B { get; set; }
    public int C { get; set; }
    public int PC { get; set; }
    public bool IsDead { get; set; }
    public LuaFunction? Function { get; set; }
    public string? Comment { get; set; }
    
    public bool IsRegisterA => A <= 255;
    public bool IsConstantB => B > 255;
    public bool IsConstantC => C > 255;
    public int ConstantBIndex => B - 256;
    public int ConstantCIndex => C - 256;
    
    public override string ToString() => (Opcode != OpCode.UNKNOWN) 
        ? $"{Opcode,-12} | {A,4} | {B,4} | {C,4}" 
        : (IsDead ? $"DEAD        | {'-',4} | {'-',4} | {'-',4}" : $"{OpNum,-12} | {A,4} | {B,4} | {C,4}");
}

public class LuaFunction
{
    public string Name { get; set; } = "";
    public List<Instruction> Instructions { get; set; } = new();
    public List<Constant> Constants { get; set; } = new();
    public List<LuaFunction> Functions { get; set; } = new();
    public int MaxStackSize { get; set; }
    public int NumParams { get; set; }
    public int NumUpvalues { get; set; }
    public int IsVarargFlag { get; set; }
    public Dictionary<int, string> LocalVariables { get; set; } = new();
    public HashSet<int> UsedRegisters { get; set; } = new();
    public bool IsMain => Name == "main";
}

#endregion

#region Bytecode Models (Version complète pour Decompiler)

namespace LuaBytecodeDecompiler
{
    public class BytecodeProcessor
    {
        private readonly byte[] _content;
        private int _position;
        public bool LittleEndian { get; private set; } = true;
        public int IntegerSize { get; private set; } = 4;
        public int SizeType { get; private set; } = 4;

        public BytecodeProcessor(byte[] data)
        {
            _content = data;
            _position = 0;
        }

        public byte? ReadByte()
        {
            if (_position >= _content.Length) return null;
            return _content[_position++];
        }

        public byte[]? ReadBytes(int count)
        {
            if (_position + count > _content.Length) return null;
            var result = new byte[count];
            Array.Copy(_content, _position, result, 0, count);
            _position += count;
            return result;
        }

        public int? ReadInteger(int size)
        {
            var bytes = ReadBytes(size);
            if (bytes == null) return null;

            int value = 0;
            if (LittleEndian)
            {
                for (int i = 0; i < size; i++)
                    value |= bytes[i] << (i * 8);
            }
            else
            {
                for (int i = 0; i < size; i++)
                    value |= bytes[i] << ((size - 1 - i) * 8);
            }
            return value;
        }

        public int? ReadIntegerValue() => ReadInteger(IntegerSize);
        public int? ReadSizeType() => ReadInteger(SizeType);

        public double? ReadNumber()
        {
            var bytes = ReadBytes(8);
            if (bytes == null) return 0;

            if (!LittleEndian)
                Array.Reverse(bytes);

            return BitConverter.ToDouble(bytes, 0);
        }

        public string? ReadString()
        {
            var length = ReadSizeType();
            if (length == null || length == 0) return null;

            if (_position + length.Value - 1 > _content.Length) return null;
            var result = Encoding.UTF8.GetString(_content, _position, length.Value - 1);
            _position += length.Value;
            return result;
        }

        private static int BinaryAnd(int a, int b)
        {
            int result = 0;
            int bitValue = 1;
            while (a > 0 && b > 0)
            {
                int aBit = a % 2;
                int bBit = b % 2;
                if (aBit + bBit > 1)
                    result += bitValue;
                a = (a - aBit) / 2;
                b = (b - bBit) / 2;
                bitValue *= 2;
            }
            return result;
        }

        private static int ArithmeticShiftRight(int value, int shift) =>
            (int)((uint)value >> shift);
    }

    public class LuaFunction
    {
        public int Id { get; set; }
        public string? SourceName { get; set; }
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        public int UpvalueCount { get; set; }
        public int ParameterCount { get; set; }
        public int VarargFlag { get; set; }
        public int StackSize { get; set; }
        public List<InstructionData> Instructions { get; set; } = new();
        public List<ConstantData> Constants { get; set; } = new();
        public List<LuaFunction> Children { get; set; } = new();
    }

    public class InstructionData
    {
        public int Opcode { get; set; }
        public int A { get; set; }
        public int B { get; set; }
        public int C { get; set; }
        public int Bx { get; set; }
        public int SBx { get; set; }
    }

    public class ConstantData
    {
        public string Type { get; set; } = "nil";
        public object? Value { get; set; }
    }

    public static class InstructionNames
    {
        private static readonly Dictionary<int, string> Names = new();

        static InstructionNames()
        {
            var type = typeof(OpCode);
            foreach (OpCode value in Enum.GetValues(type))
            {
                Names[(int)value] = value.ToString();
            }
        }

        public static string GetName(int opcode) => Names.GetValueOrDefault(opcode, opcode.ToString());
    }
}

#endregion

#region Payload Extractor

public class PayloadExtractor
{
    private readonly DeobfuscationContext _ctx;
    private readonly (string Pattern, string Description)[] _extractionPatterns = new[]
    {
        (@"\[\[(.*?)\]\]\s*:\s*gsub\s*\(\s*['""](\.+)['""]\s*,\s*function\s*\(\s*(\w+)\s*\)", "Pattern gsub standard"),
        (@"load\s*\(\s*\[\[(.*?)\]\]\s*\)", "Pattern load avec double brackets"),
        (@"n\(\s*(\d+)\s*,\s*""([^""]+)""\s*\)", "Appels à n() pour strings"),
        (@"\(\[\[(.*?)\]\]\)(?:\s*\.\.\s*\(\[\[(.*?)\]\])*", "Concaténation de longs strings")
    };
    
    public PayloadExtractor(DeobfuscationContext ctx) => _ctx = ctx;
    
    public string? Extract(string code)
    {
        _ctx.LogInfo("🔍 Extraction du payload...");
        foreach (var (pattern, description) in _extractionPatterns)
        {
            var result = ExtractWithPattern(code, pattern, description);
            if (result != null) return result;
        }
        
        var longStrings = Regex.Matches(code, @"\[\[(.*?)\]\]", RegexOptions.Singleline);
        foreach (Match match in longStrings)
        {
            if (match.Groups[1].Value.Length > 5000)
                return match.Groups[1].Value;
        }
        
        _ctx.LogWarning("Aucun payload trouvé");
        return null;
    }
    
    private string? ExtractWithPattern(string code, string pattern, string description)
    {
        var match = Regex.Match(code, pattern, RegexOptions.Singleline);
        if (match.Success)
        {
            var payload = match.Groups[1].Value;
            _ctx.LogInfo($"✓ {description} trouvé: {payload.Length} caractères");
            return payload;
        }
        return null;
    }
}

#endregion

#region XOR Decoder

public class XORDecoder
{
    private static readonly int[] CommonKeys = { 0x98, 0x42, 0x69, 0x2A, 0xFF, 0x55, 0xAA, 0x7E, 0x3B, 0x1C, 0x4D, 0xE2, 0x87, 0x13 };
    private static readonly byte[] LuaSig = { 0x1B, 0x4C, 0x75, 0x61 };
    
    public static bool IsLuaBytecode(byte[] data) => data.Length > 4 && data[0] == LuaSig[0] && data[1] == LuaSig[1] && data[2] == LuaSig[2] && data[3] == LuaSig[3];
    public static byte[] XorDecode(byte[] data, int key) => data.Select(b => (byte)(b ^ key)).ToArray();
    
    public static (byte[]? Decoded, int Key, bool Success) TryDecode(string payload)
    {
        var data = Encoding.Latin1.GetBytes(payload);
        foreach (var key in CommonKeys)
        {
            var decoded = XorDecode(data, key);
            if (IsLuaBytecode(decoded)) return (decoded, key, true);
        }
        if (IsLuaBytecode(data)) return (data, 0, true);
        return (null, 0, false);
    }
}

#endregion

#region Bytecode Deserializer (Lua 5.1)

public class Deserializer
{
    private readonly byte[] _data;
    private int _pos;
    private readonly DeobfuscationContext _ctx;
    
    public Deserializer(byte[] data, DeobfuscationContext ctx)
    {
        _data = data;
        _ctx = ctx;
    }
    
    private byte ReadByte() => _data[_pos++];
    private int ReadInt32() { var val = BitConverter.ToInt32(_data, _pos); _pos += 4; return val; }
    private short ReadInt16() { var val = BitConverter.ToInt16(_data, _pos); _pos += 2; return val; }
    private double ReadDouble() { var val = BitConverter.ToDouble(_data, _pos); _pos += 8; return val; }
    private bool ReadBool() => ReadByte() != 0;
    private byte[] ReadBytes(int n) { var val = _data[_pos..(_pos + n)]; _pos += n; return val; }
    private int GetBits(int source, int start, int end) => (source >> (start - 1)) & ((1 << (end - start + 1)) - 1);
    
    public List<Instruction> ReadInstructions(LuaFunction function)
    {
        var size = ReadInt32();
        var instructions = new List<Instruction>();
        for (int i = 0; i < size; i++)
        {
            var descriptor = ReadByte();
            if (GetBits(descriptor, 1, 1) != 0) continue;
            
            var typ = GetBits(descriptor, 2, 3);
            var mask = GetBits(descriptor, 4, 6);
            var instr = new Instruction { OpNum = ReadInt16(), A = ReadInt16(), PC = i, Function = function };
            
            if (typ == 0) { instr.B = ReadInt16(); instr.C = ReadInt16(); }
            else if (typ == 1) instr.B = ReadInt32();
            else if (typ == 2) instr.B = ReadInt32() - (1 << 16);
            else if (typ == 3) { instr.B = ReadInt32() - (1 << 16); instr.C = ReadInt16(); }
            
            instructions.Add(instr);
        }
        return instructions;
    }
    
    public List<Constant> ReadConstants()
    {
        var size = ReadInt32();
        var constants = new List<Constant>();
        for (int i = 0; i < size; i++)
        {
            var typeFlag = ReadByte();
            if (!_ctx.ConstantFormat.TryGetValue(typeFlag, out var step))
            {
                constants.Add(new NilConstant());
                continue;
            }
            if (step == ProtoStep.BOOLEAN_CONSTANT) constants.Add(new BooleanConstant(ReadBool()));
            else if (step == ProtoStep.NUMBER_CONSTANT) constants.Add(new NumberConstant(ReadDouble()));
            else if (step == ProtoStep.STRING_CONSTANT)
            {
                var length = ReadInt32();
                var data = ReadBytes(length);
                if (data.Length > 1 && data[0] > 0x7F)
                {
                    var decoded = new byte[data.Length - 1];
                    for (int j = 1; j < data.Length; j++)
                        decoded[j - 1] = (byte)((data[j] + _ctx.ConstantKey) & 0xFF);
                    constants.Add(new StringConstant(Encoding.UTF8.GetString(decoded)));
                }
                else
                    constants.Add(new StringConstant(Encoding.UTF8.GetString(data)));
            }
        }
        return constants;
    }
    
    public List<LuaFunction> ReadFunctions()
    {
        var size = ReadInt32();
        var functions = new List<LuaFunction>();
        for (int i = 0; i < size; i++) functions.Add(ReadFunction());
        return functions;
    }
    
    public LuaFunction ReadFunction()
    {
        var func = new LuaFunction();
        foreach (var step in _ctx.ProtoFormat)
        {
            if (step == ProtoStep.CONSTANTS) func.Constants = ReadConstants();
            else if (step == ProtoStep.INSTRUCTIONS) func.Instructions = ReadInstructions(func);
            else if (step == ProtoStep.NUMPARAMS) func.NumParams = ReadByte();
            else if (step == ProtoStep.FUNCTIONS) func.Functions = ReadFunctions();
        }
        return func;
    }
}

#endregion

#region OpCode Mapper

public class OpCodeMapper
{
    private static readonly Dictionary<string, (OpCode OpCode, Action<Instruction>? Modifier, string? Description)> StaticOpcodes = new()
    {
        ["91909190"] = (OpCode.MOVE, null, "Déplacement de registre"),
        ["1419090"] = (OpCode.LOADK, i => i.B--, "Chargement de constante"),
        ["91902690"] = (OpCode.LOADBOOL, null, "Chargement booléen"),
        ["91902690291529"] = (OpCode.LOADBOOL, i => i.C = 1, "Chargement booléen avec skip"),
        ["13909091"] = (OpCode.LOADNIL, null, "Chargement nil"),
        ["91909290"] = (OpCode.GETUPVAL, null, "Récupération upvalue"),
        ["91909390"] = (OpCode.GETGLOBAL, i => i.B--, "Récupération globale"),
        ["9190991909190"] = (OpCode.GETTABLE, null, "Accès table (registre)"),
        ["91909919090"] = (OpCode.GETTABLE, i => i.C += 255, "Accès table (constante)"),
        ["93909190"] = (OpCode.SETGLOBAL, i => i.B--, "Assignation globale"),
        ["92909190"] = (OpCode.SETUPVAL, null, "Assignation upvalue"),
        ["9919091909190"] = (OpCode.SETTABLE, null, "Assignation table (registre,registre)"),
        ["99190919090"] = (OpCode.SETTABLE, i => i.C += 255, "Assignation table (registre,constante)"),
        ["99190909190"] = (OpCode.SETTABLE, i => i.B += 255, "Assignation table (constante,registre)"),
        ["991909090"] = (OpCode.SETTABLE, i => { i.B += 255; i.C += 255; }, "Assignation table (constante,constante)"),
        ["919033"] = (OpCode.NEWTABLE, null, "Création table"),
        ["909190911591990"] = (OpCode.SELF, i => i.C += 255, "Méthode self (constante)"),
        ["90919091159199190"] = (OpCode.SELF, null, "Méthode self (registre)"),
        ["91901591909190"] = (OpCode.ADD, null, "Addition (registre,registre)"),
        ["919015919090"] = (OpCode.ADD, i => i.C += 255, "Addition (registre,constante)"),
        ["919015909190"] = (OpCode.ADD, i => i.B += 255, "Addition (constante,registre)"),
        ["9190159090"] = (OpCode.ADD, i => { i.B += 255; i.C += 255; }, "Addition (constante,constante)"),
        ["91901691909190"] = (OpCode.SUB, null, "Soustraction"),
        ["91901791909190"] = (OpCode.MUL, null, "Multiplication"),
        ["91901891909190"] = (OpCode.DIV, null, "Division"),
        ["91901991909190"] = (OpCode.MOD, null, "Modulo"),
        ["91902091909190"] = (OpCode.POW, null, "Puissance"),
        ["9190319190"] = (OpCode.UNM, null, "Négation unaire"),
        ["9190349190"] = (OpCode.NOT, null, "Non logique"),
        ["9190289190"] = (OpCode.LEN, null, "Longueur"),
        ["909113159032919190"] = (OpCode.CONCAT, null, "Concaténation"),
        ["2990"] = (OpCode.JMP, null, "Saut"),
        ["101225919091902915292990"] = (OpCode.EQ, null, "Égalité"),
        ["27"] = (OpCode.RETURN, null, "Retour simple"),
        ["279190"] = (OpCode.RETURN, null, "Retour avec valeur")
    };
    
    public (OpCode, Action<Instruction>?, string?) GetOpCode(string fingerprint) =>
        StaticOpcodes.TryGetValue(fingerprint, out var result) ? result : (OpCode.UNKNOWN, null, "Opcode inconnu");
}

#endregion

#region Bytecode Deobfuscator

public class BytecodeDeobfuscator
{
    private readonly LuaFunction _function;
    private readonly DeobfuscationContext _ctx;
    private readonly OpCodeMapper _mapper = new();
    
    public BytecodeDeobfuscator(LuaFunction function, DeobfuscationContext ctx)
    {
        _function = function;
        _ctx = ctx;
    }
    
    public LuaFunction Deobfuscate()
    {
        _ctx.LogInfo("🔧 Désobfuscation du bytecode...");
        DeobfuscateOpcodes(_function);
        OptimizeControlFlow(_function);
        RemoveMoonSecPrologue();
        RebuildConstantPool(_function);
        OptimizeJumps(_function);
        RemoveDeadCode(_function);
        SetFlags(_function);
        _ctx.LogSuccess("✅ Désobfuscation terminée");
        return _function;
    }
    
    private void DeobfuscateOpcodes(LuaFunction function)
    {
        var fixedCount = 0;
        foreach (var instr in function.Instructions)
        {
            var fingerprint = $"{instr.OpNum:X}";
            var (opcode, modifier, description) = _mapper.GetOpCode(fingerprint);
            if (opcode != OpCode.UNKNOWN)
            {
                instr.Opcode = opcode;
                instr.Comment = description;
                modifier?.Invoke(instr);
                fixedCount++;
            }
        }
        _ctx.LogInfo($"   ✓ Opcodes corrigés: {fixedCount}/{function.Instructions.Count}");
        foreach (var child in function.Functions) DeobfuscateOpcodes(child);
    }
    
    private void OptimizeControlFlow(LuaFunction function)
    {
        RemoveTestFlip(function);
        FixTailCalls(function);
        foreach (var child in function.Functions) OptimizeControlFlow(child);
    }
    
    private void RemoveTestFlip(LuaFunction function)
    {
        var instrs = function.Instructions;
        for (int i = 0; i < instrs.Count - 2; i++)
        {
            var instr = instrs[i];
            var next1 = instrs[i + 1];
            var next2 = instrs[i + 2];
            if ((instr.Opcode == OpCode.EQ || instr.Opcode == OpCode.LT || instr.Opcode == OpCode.LE) &&
                next1.Opcode == OpCode.JMP && next2.Opcode == OpCode.JMP)
            {
                instr.A = instr.A == 0 ? 1 : 0;
                instrs.RemoveAt(i + 1);
                i--;
            }
        }
    }
    
    private void FixTailCalls(LuaFunction function)
    {
        var instrs = function.Instructions;
        for (int i = 0; i < instrs.Count; i++)
        {
            if (instrs[i].Opcode == OpCode.TAILCALL)
            {
                if (i + 1 >= instrs.Count || instrs[i + 1].Opcode != OpCode.RETURN)
                {
                    var ret = new Instruction { Opcode = OpCode.RETURN, A = instrs[i].A };
                    instrs.Insert(i + 1, ret);
                    i++;
                }
            }
        }
    }
    
    private void RemoveMoonSecPrologue()
    {
        foreach (var instr in _function.Instructions)
        {
            if (instr.Opcode == OpCode.EQ && instr.C > 255)
            {
                var constIdx = instr.C - 256;
                if (constIdx < _function.Constants.Count && 
                    _function.Constants[constIdx] is StringConstant strConst &&
                    strConst.Value.Contains("MoonSec V3"))
                {
                    var idx = _function.Instructions.IndexOf(instr);
                    for (int j = idx; j < _function.Instructions.Count; j++)
                    {
                        if (_function.Instructions[j].Opcode == OpCode.RETURN)
                        {
                            _function.Instructions.RemoveRange(0, j + 1);
                            _ctx.LogInfo($"   ✓ Prologue MoonSec supprimé");
                            break;
                        }
                    }
                    break;
                }
            }
        }
    }
    
    private void RebuildConstantPool(LuaFunction function)
    {
        var remapping = new Dictionary<int, int>();
        var newOrder = new List<Constant>();
        var nextIdx = 0;
        int Remap(int oldIdx)
        {
            if (!remapping.ContainsKey(oldIdx))
            {
                remapping[oldIdx] = nextIdx++;
                newOrder.Add(function.Constants[oldIdx]);
            }
            return remapping[oldIdx];
        }
        int RemapRk(int operand) => operand >= 256 ? Remap(operand - 256) + 256 : operand;
        
        foreach (var instr in function.Instructions)
        {
            if (instr.Opcode == OpCode.LOADK || instr.Opcode == OpCode.GETGLOBAL || instr.Opcode == OpCode.SETGLOBAL)
                instr.B = Remap(instr.B);
            else if (instr.Opcode is OpCode.SETTABLE or OpCode.EQ or OpCode.LT or OpCode.LE or
                     OpCode.ADD or OpCode.SUB or OpCode.MUL or OpCode.DIV or OpCode.MOD or OpCode.POW)
            {
                instr.B = RemapRk(instr.B);
                instr.C = RemapRk(instr.C);
            }
            else if (instr.Opcode is OpCode.GETTABLE or OpCode.SELF)
                instr.C = RemapRk(instr.C);
        }
        function.Constants = newOrder;
        _ctx.LogInfo($"   ✓ Constantes réorganisées: {newOrder.Count}");
        foreach (var child in function.Functions) RebuildConstantPool(child);
    }
    
    private void OptimizeJumps(LuaFunction function)
    {
        var instrs = function.Instructions;
        var pos = instrs.Select((instr, index) => new { instr, index }).ToDictionary(x => x.instr, x => x.index);
        foreach (var instr in instrs)
        {
            if (instr.Opcode == OpCode.JMP && pos.ContainsKey(instr))
            {
                int targetIdx = pos[instr] + instr.B + 1;
                if (targetIdx == pos[instr] + 1) instr.IsDead = true;
                else if (targetIdx >= 0 && targetIdx < instrs.Count && instrs[targetIdx].Opcode == OpCode.JMP)
                {
                    var target = instrs[targetIdx];
                    int finalTargetIdx = pos[target] + target.B + 1;
                    instr.B = finalTargetIdx - pos[instr] - 1;
                }
            }
        }
        instrs.RemoveAll(i => i.IsDead);
        foreach (var child in function.Functions) OptimizeJumps(child);
    }
    
    private void RemoveDeadCode(LuaFunction function)
    {
        var instrs = function.Instructions;
        var reachable = new HashSet<Instruction>();
        var workList = new Queue<Instruction>();
        if (instrs.Count > 0) workList.Enqueue(instrs[0]);
        
        while (workList.Count > 0)
        {
            var current = workList.Dequeue();
            if (!reachable.Add(current)) continue;
            int idx = instrs.IndexOf(current);
            if (idx < 0) continue;
            if (current.Opcode == OpCode.JMP)
            {
                int targetIdx = idx + current.B + 1;
                if (targetIdx >= 0 && targetIdx < instrs.Count) workList.Enqueue(instrs[targetIdx]);
            }
            else if (current.Opcode != OpCode.RETURN && current.Opcode != OpCode.TAILCALL)
            {
                if (idx + 1 < instrs.Count) workList.Enqueue(instrs[idx + 1]);
            }
        }
        int deadCount = 0;
        foreach (var instr in instrs) if (!reachable.Contains(instr)) { instr.IsDead = true; deadCount++; }
        if (deadCount > 0) _ctx.LogInfo($"   ✓ {deadCount} instructions mortes supprimées");
        instrs.RemoveAll(i => i.IsDead);
        foreach (var child in function.Functions) RemoveDeadCode(child);
    }
    
    private void SetFlags(LuaFunction function)
    {
        function.IsVarargFlag = 0;
        var maxA = 0;
        foreach (var instr in function.Instructions) { if (instr.A > maxA) maxA = instr.A; if (instr.Opcode == OpCode.VARARG) function.IsVarargFlag = 2; }
        function.MaxStackSize = maxA + 1;
        foreach (var child in function.Functions) SetFlags(child);
    }
}

#endregion

#region Bytecode Analyzer & Source Reconstructor

public class BytecodeAnalyzer
{
    private readonly LuaFunction _function;
    private readonly Dictionary<int, string> _variableNames = new();
    private int _nextVarId = 0;
    
    public BytecodeAnalyzer(LuaFunction function)
    {
        _function = function;
    }
    
    public void Analyze()
    {
        foreach (var instr in _function.Instructions)
        {
            _function.UsedRegisters.Add(instr.A);
            if (!instr.IsConstantB) _function.UsedRegisters.Add(instr.B);
            if (!instr.IsConstantC) _function.UsedRegisters.Add(instr.C);
        }
        var sortedRegs = _function.UsedRegisters.OrderBy(r => r).ToList();
        foreach (var reg in sortedRegs) _function.LocalVariables[reg] = GetVariableName(reg);
        foreach (var child in _function.Functions) new BytecodeAnalyzer(child).Analyze();
    }
    
    private string GetVariableName(int reg)
    {
        if (_variableNames.TryGetValue(reg, out var name)) return name;
        if (reg < _function.NumParams) name = $"param{reg + 1}";
        else name = $"v{_nextVarId++}";
        _variableNames[reg] = name;
        return name;
    }
    
    public string GetRegisterName(int reg, LuaFunction func) => func.LocalVariables.TryGetValue(reg, out var name) ? name : $"R{reg}";
}

public class LuaSourceReconstructor
{
    private readonly LuaFunction _function;
    private readonly BytecodeAnalyzer _analyzer;
    private readonly bool _prettyPrint;
    private readonly StringBuilder _output = new();
    private int _indentLevel = 0;
    
    public LuaSourceReconstructor(LuaFunction function, bool prettyPrint)
    {
        _function = function;
        _prettyPrint = prettyPrint;
        _analyzer = new BytecodeAnalyzer(function);
        _analyzer.Analyze();
    }
    
    public string Reconstruct()
    {
        _output.AppendLine("--[[\n    Script désobfusqué avec MoonSec V3 Ultimate Deobfuscator\n--]]\n");
        ReconstructFunction(_function);
        return _output.ToString();
    }
    
    private void ReconstructFunction(LuaFunction func)
    {
        if (!func.IsMain)
        {
            Indent();
            var parameters = new List<string>();
            for (int i = 0; i < func.NumParams; i++) parameters.Add(_analyzer.GetRegisterName(i, func));
            if (func.IsVarargFlag == 2) parameters.Add(parameters.Count > 0 ? "..." : "...");
            _output.Append($"function {func.Name}({string.Join(", ", parameters)})");
            _output.AppendLine(_prettyPrint ? "" : " ");
            if (_prettyPrint) _indentLevel++;
        }
        
        ReconstructInstructions(func);
        
        foreach (var child in func.Functions) ReconstructFunction(child);
        
        if (!func.IsMain)
        {
            if (_prettyPrint) _indentLevel--;
            Indent();
            _output.AppendLine("end\n");
        }
    }
    
    private void ReconstructInstructions(LuaFunction func)
    {
        int i = 0;
        while (i < func.Instructions.Count)
        {
            var instr = func.Instructions[i];
            Indent();
            
            switch (instr.Opcode)
            {
                case OpCode.LOADK: ReconstructLoadK(instr, func); break;
                case OpCode.MOVE: ReconstructMove(instr, func); break;
                case OpCode.GETGLOBAL: ReconstructGetGlobal(instr, func); break;
                case OpCode.SETGLOBAL: ReconstructSetGlobal(instr, func); break;
                case OpCode.GETTABLE: ReconstructGetTable(instr, func); break;
                case OpCode.SETTABLE: ReconstructSetTable(instr, func); break;
                case OpCode.ADD: case OpCode.SUB: case OpCode.MUL: case OpCode.DIV: case OpCode.MOD: case OpCode.POW: ReconstructBinaryOp(instr, func); break;
                case OpCode.CALL: i = ReconstructCall(instr, func, i); break;
                case OpCode.RETURN: ReconstructReturn(instr, func); break;
                case OpCode.JMP: ReconstructJump(instr, func, i); break;
                case OpCode.FORLOOP: case OpCode.FORPREP: i = ReconstructForLoop(instr, func, i); break;
                case OpCode.NEWTABLE: ReconstructNewTable(instr, func); break;
                default: _output.AppendLine($"-- Instruction non reconstruite: {instr.Opcode}"); break;
            }
            i++;
        }
    }
    
    private void ReconstructLoadK(Instruction instr, LuaFunction func)
    {
        string dest = _analyzer.GetRegisterName(instr.A, func);
        string value = instr.B < func.Constants.Count ? func.Constants[instr.B].ToLuaString() : "nil";
        _output.AppendLine($"{dest} = {value};");
    }
    private void ReconstructMove(Instruction instr, LuaFunction func)
    {
        string dest = _analyzer.GetRegisterName(instr.A, func);
        string src = _analyzer.GetRegisterName(instr.B, func);
        _output.AppendLine($"{dest} = {src};");
    }
    private void ReconstructGetGlobal(Instruction instr, LuaFunction func)
    {
        string dest = _analyzer.GetRegisterName(instr.A, func);
        string globalName = instr.B < func.Constants.Count ? (func.Constants[instr.B] as StringConstant)?.Value ?? $"const_{instr.B}" : $"const_{instr.B}";
        _output.AppendLine($"{dest} = {globalName};");
    }
    private void ReconstructSetGlobal(Instruction instr, LuaFunction func)
    {
        string globalName = instr.B < func.Constants.Count ? (func.Constants[instr.B] as StringConstant)?.Value ?? $"const_{instr.B}" : $"const_{instr.B}";
        string src = _analyzer.GetRegisterName(instr.A, func);
        _output.AppendLine($"{globalName} = {src};");
    }
    private void ReconstructGetTable(Instruction instr, LuaFunction func)
    {
        string dest = _analyzer.GetRegisterName(instr.A, func);
        string table = _analyzer.GetRegisterName(instr.B, func);
        string key = instr.IsConstantC ? func.Constants[instr.ConstantCIndex].ToLuaString() : _analyzer.GetRegisterName(instr.C, func);
        _output.AppendLine($"{dest} = {table}[{key}];");
    }
    private void ReconstructSetTable(Instruction instr, LuaFunction func)
    {
        string table = _analyzer.GetRegisterName(instr.A, func);
        string key = instr.IsConstantB ? func.Constants[instr.ConstantBIndex].ToLuaString() : _analyzer.GetRegisterName(instr.B, func);
        string value = instr.IsConstantC ? func.Constants[instr.ConstantCIndex].ToLuaString() : _analyzer.GetRegisterName(instr.C, func);
        _output.AppendLine($"{table}[{key}] = {value};");
    }
    private void ReconstructBinaryOp(Instruction instr, LuaFunction func)
    {
        string op = instr.Opcode.ToString() switch { "ADD" => "+", "SUB" => "-", "MUL" => "*", "DIV" => "/", "MOD" => "%", "POW" => "^", _ => "?" };
        string dest = _analyzer.GetRegisterName(instr.A, func);
        string left = instr.IsConstantB ? func.Constants[instr.ConstantBIndex].ToLuaString() : _analyzer.GetRegisterName(instr.B, func);
        string right = instr.IsConstantC ? func.Constants[instr.ConstantCIndex].ToLuaString() : _analyzer.GetRegisterName(instr.C, func);
        _output.AppendLine($"{dest} = {left} {op} {right};");
    }
    private int ReconstructCall(Instruction instr, LuaFunction func, int index)
    {
        string funcReg = _analyzer.GetRegisterName(instr.A, func);
        var args = new List<string>();
        for (int j = 1; j < instr.B; j++) args.Add(_analyzer.GetRegisterName(instr.A + j, func));
        if (instr.C > 1)
        {
            var results = new List<string>();
            for (int j = 0; j < instr.C - 1; j++) results.Add(_analyzer.GetRegisterName(instr.A + j, func));
            _output.Append($"{string.Join(", ", results)} = ");
        }
        _output.AppendLine($"{funcReg}({string.Join(", ", args)});");
        return index;
    }
    private void ReconstructReturn(Instruction instr, LuaFunction func)
    {
        if (instr.B == 1) _output.AppendLine("return;");
        else if (instr.B > 1)
        {
            var returns = new List<string>();
            for (int j = 0; j < instr.B - 1; j++) returns.Add(_analyzer.GetRegisterName(instr.A + j, func));
            _output.AppendLine($"return {string.Join(", ", returns)};");
        }
    }
    private void ReconstructJump(Instruction instr, LuaFunction func, int currentIndex)
    {
        int targetIndex = currentIndex + instr.B + 1;
        _output.AppendLine(targetIndex >= 0 && targetIndex < func.Instructions.Count ? $"-- goto label_{targetIndex}" : $"-- jump to {currentIndex + instr.B + 1}");
    }
    private int ReconstructForLoop(Instruction instr, LuaFunction func, int index)
    {
        string loopVar = _analyzer.GetRegisterName(instr.A, func);
        if (instr.Opcode == OpCode.FORPREP) { _output.AppendLine($"for {loopVar} = ... do"); if (_prettyPrint) _indentLevel++; }
        else { if (_prettyPrint) _indentLevel--; _output.AppendLine("end"); }
        return index;
    }
    private void ReconstructNewTable(Instruction instr, LuaFunction func)
    {
        string dest = _analyzer.GetRegisterName(instr.A, func);
        _output.AppendLine($"{dest} = {{}};");
    }
    
    private void Indent() { if (_prettyPrint) _output.Append(' ', _indentLevel * 4); }
}

#endregion

#region Unluac Integration

public class UnluacDecompiler
{
    private readonly DeobfuscationContext _ctx;
    private const string UnluacJarUrl = "https://github.com/HansWessels/unluac/releases/download/2025.02.14/unluac.jar";
    private const string UnluacJarPath = "unluac.jar";
    
    public UnluacDecompiler(DeobfuscationContext ctx) => _ctx = ctx;
    
    public async Task<bool> DownloadUnluacIfNeeded()
    {
        if (File.Exists(UnluacJarPath)) { _ctx.LogInfo($"✅ unluac.jar trouvé"); return true; }
        _ctx.LogInfo($"📥 Téléchargement de unluac.jar...");
        try
        {
            using var httpClient = new HttpClient();
            httpClient.Timeout = TimeSpan.FromMinutes(2);
            var response = await httpClient.GetAsync(UnluacJarUrl);
            response.EnsureSuccessStatusCode();
            var jarBytes = await response.Content.ReadAsByteArrayAsync();
            await File.WriteAllBytesAsync(UnluacJarPath, jarBytes);
            _ctx.LogSuccess($"unluac.jar téléchargé ({jarBytes.Length / 1024 / 1024:F2} MB)");
            return true;
        }
        catch (Exception ex)
        {
            _ctx.LogError($"Échec du téléchargement: {ex.Message}");
            _ctx.LogInfo("Téléchargez-le manuellement depuis: https://github.com/HansWessels/unluac/releases");
            return false;
        }
    }
    
    public async Task<string?> Decompile(string bytecodePath, string outputPath)
    {
        if (!File.Exists(UnluacJarPath)) { _ctx.LogError("unluac.jar non trouvé"); return null; }
        if (!await CheckJava()) return null;
        
        _ctx.LogInfo("🔧 Décompilation avec unluac...");
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "java",
                    Arguments = $"-jar \"{UnluacJarPath}\" \"{bytecodePath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            
            if (process.ExitCode != 0 || !string.IsNullOrEmpty(error))
                return await TryDisassemble(bytecodePath, outputPath);
            
            await File.WriteAllTextAsync(outputPath, output);
            _ctx.LogSuccess($"✅ Source décompilé: {outputPath}");
            return output;
        }
        catch (Exception ex)
        {
            _ctx.LogError($"Erreur décompilation: {ex.Message}");
            return await TryDisassemble(bytecodePath, outputPath);
        }
    }
    
    private async Task<string?> TryDisassemble(string bytecodePath, string outputPath)
    {
        _ctx.LogInfo("🔄 Tentative de désassemblage...");
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "java",
                    Arguments = $"-jar \"{UnluacJarPath}\" --disassemble \"{bytecodePath}\"",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode == 0)
            {
                await File.WriteAllTextAsync(outputPath, output);
                _ctx.LogSuccess($"✅ Désassemblage réussi: {outputPath}");
                return output;
            }
            _ctx.LogError($"❌ Échec désassemblage: {error}");
            return null;
        }
        catch (Exception ex)
        {
            _ctx.LogError($"Erreur désassemblage: {ex.Message}");
            return null;
        }
    }
    
    private async Task<bool> CheckJava()
    {
        try
        {
            var javaCheck = Process.Start(new ProcessStartInfo
            {
                FileName = "java",
                Arguments = "-version",
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (javaCheck == null) return false;
            await javaCheck.WaitForExitAsync();
            return javaCheck.ExitCode == 0;
        }
        catch { return false; }
    }
}

#endregion

#region Lua Bytecode Decompiler (Internal)

public class LuaBytecodeDecompiler
{
    private static int _functionIdCounter = 0;

    public static void ProcessHeader(LuaBytecodeDecompiler.BytecodeProcessor processor)
    {
        if (processor.ReadByte() != 0x1B || processor.ReadByte() != 0x4C ||
            processor.ReadByte() != 0x75 || processor.ReadByte() != 0x61)
            throw new InvalidDataException("Invalid Lua bytecode format");

        processor.ReadByte(); // version
        processor.ReadByte(); // format
        var endianFlag = processor.ReadByte();
        processor.LittleEndian = (endianFlag == 1);
        processor.IntegerSize = processor.ReadByte() ?? 4;
        processor.SizeType = processor.ReadByte() ?? 4;
        processor.ReadByte(); // instruction size
        processor.ReadByte(); // number size
        processor.ReadByte(); // integral flag
    }

    public static LuaBytecodeDecompiler.LuaFunction ProcessFunction(LuaBytecodeDecompiler.BytecodeProcessor processor, LuaBytecodeDecompiler.LuaFunction? parent = null)
    {
        var func = new LuaBytecodeDecompiler.LuaFunction
        {
            Id = ++_functionIdCounter,
            SourceName = processor.ReadString(),
            StartLine = processor.ReadIntegerValue() ?? 0,
            EndLine = processor.ReadIntegerValue() ?? 0,
            UpvalueCount = processor.ReadByte() ?? 0,
            ParameterCount = processor.ReadByte() ?? 0,
            VarargFlag = processor.ReadByte() ?? 0,
            StackSize = processor.ReadByte() ?? 0
        };

        var instructionCount = processor.ReadIntegerValue() ?? 0;
        for (int i = 0; i < instructionCount; i++)
        {
            var insValue = processor.ReadIntegerValue() ?? 0;
            var op = insValue % 64;
            var a = (insValue / 64) % 256;
            var c = (insValue / 16384) % 512;
            var b = (insValue / 8388608) % 512;
            var bx = (insValue / 16384) % 262144;
            var sbx = bx - 131071;

            func.Instructions.Add(new LuaBytecodeDecompiler.InstructionData
            {
                Opcode = op,
                A = a,
                B = b,
                C = c,
                Bx = bx,
                SBx = sbx
            });
        }

        var constantCount = processor.ReadIntegerValue() ?? 0;
        for (int i = 0; i < constantCount; i++)
        {
            var constType = processor.ReadByte() ?? 0;
            var constant = new LuaBytecodeDecompiler.ConstantData();

            switch (constType)
            {
                case 0:
                    constant.Type = "nil";
                    break;
                case 1:
                    constant.Type = "boolean";
                    constant.Value = (processor.ReadByte() ?? 0) != 0;
                    break;
                case 3:
                    constant.Type = "number";
                    constant.Value = processor.ReadNumber() ?? 0.0;
                    break;
                case 4:
                    constant.Type = "string";
                    constant.Value = processor.ReadString() ?? "";
                    break;
            }

            func.Constants.Add(constant);
        }

        var childCount = processor.ReadIntegerValue() ?? 0;
        for (int i = 0; i < childCount; i++)
            func.Children.Add(ProcessFunction(processor, func));

        var lineInfoCount = processor.ReadIntegerValue() ?? 0;
        for (int i = 0; i < lineInfoCount; i++)
            processor.ReadIntegerValue();

        var localCount = processor.ReadIntegerValue() ?? 0;
        for (int i = 0; i < localCount; i++)
        {
            processor.ReadString();
            processor.ReadIntegerValue();
            processor.ReadIntegerValue();
        }

        var upvalueCount = processor.ReadIntegerValue() ?? 0;
        for (int i = 0; i < upvalueCount; i++)
            processor.ReadString();

        return func;
    }

    public static string Decompile(byte[] bytecode)
    {
        var processor = new LuaBytecodeDecompiler.BytecodeProcessor(bytecode);
        ProcessHeader(processor);
        var mainFunc = ProcessFunction(processor);

        var ctx = CreateContext(mainFunc, null);
        ctx.OutputLines.Add($"-- source: {mainFunc.SourceName ?? ""}");
        ctx.OutputLines.Add("-- version: lua51");
        ctx.OutputLines.Add($"-- lines: [{mainFunc.StartLine}, {mainFunc.EndLine}] id: {mainFunc.Id}");

        ReconstructFunction(ctx, mainFunc);

        return string.Join("\n", ctx.OutputLines);
    }

    #region Reconstruction Context

    public class ReconstructionContext
    {
        public LuaBytecodeDecompiler.LuaFunction Function { get; set; }
        public ReconstructionContext? Parent { get; set; }
        public Dictionary<int, string> ExpressionMap { get; set; } = new();
        public Dictionary<int, string> RegisterNames { get; set; } = new();
        public HashSet<int> DeclaredRegisters { get; set; } = new();
        public SelfInfo? SelfInformation { get; set; }
        public Dictionary<int, TableInfo> TableData { get; set; } = new();
        public Dictionary<int, string> PendingClosures { get; set; } = new();
        public int IndentationLevel { get; set; }
        public List<string> OutputLines { get; set; } = new();
        public FlowAnalysis FlowData { get; set; }

        public class SelfInfo
        {
            public string? Object { get; set; }
            public string? Method { get; set; }
            public string? MethodRaw { get; set; }
        }

        public class TableInfo
        {
            public List<TableEntry> Entries { get; set; } = new();
            public List<string> ArrayEntries { get; set; } = new();
            public bool ContainsFunctions { get; set; }
        }

        public class TableEntry
        {
            public string? Key { get; set; }
            public string? Value { get; set; }
            public bool SafeKey { get; set; }
        }

        public class FlowAnalysis
        {
            public Dictionary<int, List<string>> BlockBoundaries { get; set; } = new();
        }
    }

    private static string GenerateRegisterName(int reg, int funcId) =>
        $"reg{reg}_{funcId}";

    private static string ConstantToString(LuaBytecodeDecompiler.ConstantData constant) =>
        constant.Type switch
        {
            "nil" => "nil",
            "boolean" => ((bool)constant.Value!) ? "true" : "false",
            "number" => constant.Value?.ToString()?.Replace(',', '.') ?? "0",
            "string" => $"\"{EscapeString((string)constant.Value!)}\"",
            _ => "unknown"
        };

    private static string EscapeString(string s) =>
        s.Replace("\\", "\\\\")
         .Replace("\"", "\\\"")
         .Replace("\n", "\\n")
         .Replace("\r", "\\r")
         .Replace("\t", "\\t");

    private static bool IsValidIdentifier(string name) =>
        !string.IsNullOrEmpty(name) && char.IsLetter(name[0]) && name.All(c => char.IsLetterOrDigit(c) || c == '_');

    private static string GetRegisterName(ReconstructionContext ctx, int reg)
    {
        if (!ctx.RegisterNames.ContainsKey(reg))
            ctx.RegisterNames[reg] = GenerateRegisterName(reg, ctx.Function.Id);
        return ctx.RegisterNames[reg];
    }

    private static string GetExpression(ReconstructionContext ctx, int reg) =>
        ctx.ExpressionMap.TryGetValue(reg, out var expr) ? expr : GetRegisterName(ctx, reg);

    private static void SetExpression(ReconstructionContext ctx, int reg, string expr) =>
        ctx.ExpressionMap[reg] = expr;

    private static string GetRkValue(ReconstructionContext ctx, int rk)
    {
        if (rk < 256)
            return GetExpression(ctx, rk);
        return ConstantToString(ctx.Function.Constants[rk - 256]);
    }

    private static string ResolveUpvalue(int index) => $"upvalue_{index}";

    private static ReconstructionContext.FlowAnalysis AnalyzeControlFlow(LuaBytecodeDecompiler.LuaFunction func)
    {
        var boundaries = new Dictionary<int, List<string>>();

        for (int pc = 0; pc < func.Instructions.Count; pc++)
        {
            var ins = func.Instructions[pc];

            if (ins.Opcode == (int)OpCode.EQ || ins.Opcode == (int)OpCode.LT ||
                ins.Opcode == (int)OpCode.LE || ins.Opcode == (int)OpCode.TEST ||
                ins.Opcode == (int)OpCode.TESTSET)
            {
                var nextIns = pc + 1 < func.Instructions.Count ? func.Instructions[pc + 1] : null;
                if (nextIns?.Opcode == (int)OpCode.JMP)
                {
                    int target = pc + 2 + nextIns.SBx;
                    if (!boundaries.ContainsKey(target))
                        boundaries[target] = new List<string>();
                    boundaries[target].Add("conditional");
                }
                else
                {
                    if (!boundaries.ContainsKey(pc + 2))
                        boundaries[pc + 2] = new List<string>();
                    boundaries[pc + 2].Add("conditional");
                }
            }

            if (ins.Opcode == (int)OpCode.FORPREP)
            {
                int loopEnd = pc + 1 + ins.SBx + 1;
                if (!boundaries.ContainsKey(loopEnd))
                    boundaries[loopEnd] = new List<string>();
                boundaries[loopEnd].Add("iteration");
            }
        }

        return new ReconstructionContext.FlowAnalysis { BlockBoundaries = boundaries };
    }

    private static ReconstructionContext CreateContext(LuaBytecodeDecompiler.LuaFunction func, ReconstructionContext? parent) =>
        new()
        {
            Function = func,
            Parent = parent,
            FlowData = AnalyzeControlFlow(func)
        };

    private static string BuildTableExpression(ReconstructionContext ctx, int reg, int indent)
    {
        if (!ctx.TableData.TryGetValue(reg, out var tableInfo))
            return "{}";

        var parts = new List<string>();
        foreach (var entry in tableInfo.Entries)
        {
            if (entry.SafeKey)
                parts.Add($"{entry.Key} = {entry.Value}");
            else
                parts.Add($"[{entry.Key}] = {entry.Value}");
        }
        parts.AddRange(tableInfo.ArrayEntries);

        if (parts.Count == 0) return "{}";

        if (parts.Count <= 3 && !tableInfo.ContainsFunctions)
            return "{" + string.Join(", ", parts) + "}";

        var lines = new List<string> { "{" };
        foreach (var part in parts)
            lines.Add(new string(' ', (indent + 1) * 4) + part + ",");
        lines.Add(new string(' ', indent * 4) + "}");
        return string.Join("\n", lines);
    }

    private static bool CanInlineFunction(ReconstructionContext ctx, int reg) => false;

    private static string ReconstructInline(ReconstructionContext ctx, LuaBytecodeDecompiler.LuaFunction proto, int indent)
    {
        var childCtx = CreateContext(proto, ctx);
        childCtx.IndentationLevel = 0;
        ReconstructFunction(childCtx, proto);

        var lines = new List<string> { "function(...)" };
        lines.AddRange(childCtx.OutputLines);
        lines.Add("end");
        return string.Join("\n", lines);
    }

    public static void ReconstructFunction(ReconstructionContext ctx, LuaBytecodeDecompiler.LuaFunction func)
    {
        var instructions = func.Instructions;
        int pc = 0;
        var flowData = ctx.FlowData;

        while (pc < instructions.Count)
        {
            if (flowData.BlockBoundaries.TryGetValue(pc, out var blockTypes))
            {
                foreach (var _ in blockTypes)
                {
                    ctx.IndentationLevel = Math.Max(0, ctx.IndentationLevel - 1);
                    OutputLine(ctx, "end");
                }
            }

            var ins = instructions[pc];
            int op = ins.Opcode;
            int a = ins.A;
            int b = ins.B;
            int c = ins.C;
            int bx = ins.Bx;
            int sbx = ins.SBx;

            switch ((OpCode)op)
            {
                case OpCode.MOVE:
                    SetExpression(ctx, a, GetExpression(ctx, b));
                    break;

                case OpCode.LOADK:
                    SetExpression(ctx, a, ConstantToString(func.Constants[bx]));
                    break;

                case OpCode.LOADBOOL:
                    SetExpression(ctx, a, b != 0 ? "true" : "false");
                    if (c != 0) pc++;
                    break;

                case OpCode.LOADNIL:
                    for (int i = a; i <= b; i++)
                        SetExpression(ctx, i, "nil");
                    break;

                case OpCode.GETUPVAL:
                    SetExpression(ctx, a, ResolveUpvalue(b));
                    break;

                case OpCode.GETGLOBAL:
                    SetExpression(ctx, a, (string)func.Constants[bx].Value!);
                    break;

                case OpCode.GETTABLE:
                    {
                        string obj = GetExpression(ctx, b);
                        string key = GetRkValue(ctx, c);

                        if (c >= 256)
                        {
                            var constKey = func.Constants[c - 256];
                            if (constKey.Type == "string" && IsValidIdentifier((string)constKey.Value!))
                                SetExpression(ctx, a, $"{obj}.{constKey.Value}");
                            else
                                SetExpression(ctx, a, $"{obj}[{key}]");
                        }
                        else
                        {
                            SetExpression(ctx, a, $"{obj}[{key}]");
                        }
                    }
                    break;

                case OpCode.SETGLOBAL:
                    OutputLine(ctx, $"{func.Constants[bx].Value} = {GetExpression(ctx, a)}");
                    break;

                case OpCode.SETUPVAL:
                    OutputLine(ctx, $"{ResolveUpvalue(b)} = {GetExpression(ctx, a)}");
                    break;

                case OpCode.SETTABLE:
                    {
                        string key = GetRkValue(ctx, b);
                        string value = c < 256 && ctx.PendingClosures.ContainsKey(c) 
                            ? ctx.PendingClosures[c] 
                            : GetRkValue(ctx, c);

                        if (c < 256) ctx.PendingClosures.Remove(c);

                        if (ctx.TableData.TryGetValue(a, out var tableInfo))
                        {
                            bool safeKey = false;
                            string keyName = key;
                            if (b >= 256)
                            {
                                var constKey = func.Constants[b - 256];
                                if (constKey.Type == "string" && IsValidIdentifier((string)constKey.Value!))
                                {
                                    safeKey = true;
                                    keyName = (string)constKey.Value!;
                                }
                            }

                            if (value.StartsWith("function("))
                                tableInfo.ContainsFunctions = true;

                            tableInfo.Entries.Add(new ReconstructionContext.TableEntry
                            {
                                Key = keyName,
                                Value = value,
                                SafeKey = safeKey
                            });
                        }
                        else
                        {
                            string obj = GetExpression(ctx, a);
                            string target = b >= 256
                                ? (func.Constants[b - 256].Type == "string" && IsValidIdentifier((string)func.Constants[b - 256].Value!)
                                    ? $"{obj}.{func.Constants[b - 256].Value}"
                                    : $"{obj}[{key}]")
                                : $"{obj}[{key}]";
                            OutputLine(ctx, $"{target} = {value}");
                        }
                    }
                    break;

                case OpCode.NEWTABLE:
                    ctx.TableData[a] = new ReconstructionContext.TableInfo();
                    SetExpression(ctx, a, null!);
                    break;

                case OpCode.SELF:
                    {
                        string obj = GetExpression(ctx, b);
                        string? methodName = null;
                        if (c >= 256)
                        {
                            var constMethod = func.Constants[c - 256];
                            if (constMethod.Type == "string")
                                methodName = (string)constMethod.Value!;
                        }

                        ctx.SelfInformation = new ReconstructionContext.SelfInfo
                        {
                            Object = obj,
                            Method = methodName,
                            MethodRaw = GetRkValue(ctx, c)
                        };

                        SetExpression(ctx, a + 1, obj);
                        if (methodName != null && IsValidIdentifier(methodName))
                            SetExpression(ctx, a, $"{obj}:{methodName}");
                        else
                            SetExpression(ctx, a, $"{obj}[{ctx.SelfInformation.MethodRaw}]");
                    }
                    break;

                case OpCode.ADD:
                case OpCode.SUB:
                case OpCode.MUL:
                case OpCode.DIV:
                case OpCode.MOD:
                case OpCode.POW:
                    {
                        string opStr = op switch
                        {
                            (int)OpCode.ADD => "+",
                            (int)OpCode.SUB => "-",
                            (int)OpCode.MUL => "*",
                            (int)OpCode.DIV => "/",
                            (int)OpCode.MOD => "%",
                            (int)OpCode.POW => "^",
                            _ => "?"
                        };
                        SetExpression(ctx, a, $"{GetRkValue(ctx, b)} {opStr} {GetRkValue(ctx, c)}");
                    }
                    break;

                case OpCode.UNM:
                    SetExpression(ctx, a, $"-{GetExpression(ctx, b)}");
                    break;

                case OpCode.NOT:
                    SetExpression(ctx, a, $"not {GetExpression(ctx, b)}");
                    break;

                case OpCode.LEN:
                    SetExpression(ctx, a, $"#{GetExpression(ctx, b)}");
                    break;

                case OpCode.CONCAT:
                    {
                        var parts = new List<string>();
                        for (int i = b; i <= c; i++)
                            parts.Add(GetExpression(ctx, i));
                        SetExpression(ctx, a, string.Join(" .. ", parts));
                    }
                    break;

                case OpCode.JMP:
                    break;

                case OpCode.EQ:
                case OpCode.LT:
                case OpCode.LE:
                    {
                        string cmp = op switch
                        {
                            (int)OpCode.EQ => a != 0 ? "~=" : "==",
                            (int)OpCode.LT => a != 0 ? ">=" : "<",
                            (int)OpCode.LE => a != 0 ? ">" : "<=",
                            _ => "?"
                        };
                        OutputLine(ctx, $"if {GetRkValue(ctx, b)} {cmp} {GetRkValue(ctx, c)} then");
                        ctx.IndentationLevel++;
                    }
                    break;

                case OpCode.TEST:
                    {
                        string cond = c == 0 ? $"not {GetExpression(ctx, a)}" : GetExpression(ctx, a);
                        OutputLine(ctx, $"if {cond} then");
                        ctx.IndentationLevel++;
                    }
                    break;

                case OpCode.TESTSET:
                    {
                        string cond = c == 0 ? $"not {GetExpression(ctx, b)}" : GetExpression(ctx, b);
                        SetExpression(ctx, a, GetExpression(ctx, b));
                        OutputLine(ctx, $"if {cond} then");
                        ctx.IndentationLevel++;
                    }
                    break;

                case OpCode.CALL:
                    {
                        string funcExpr;
                        var args = new List<string>();

                        if (ctx.SelfInformation != null)
                        {
                            var self = ctx.SelfInformation;
                            if (self.Method != null && IsValidIdentifier(self.Method))
                                funcExpr = $"{self.Object}:{self.Method}";
                            else
                                funcExpr = $"{self.Object}[{self.MethodRaw}]";

                            if (b > 2)
                            {
                                for (int i = a + 2; i <= a + b - 1; i++)
                                {
                                    string arg = GetExpression(ctx, i);
                                    if (ctx.TableData.ContainsKey(i))
                                    {
                                        arg = BuildTableExpression(ctx, i, ctx.IndentationLevel);
                                        ctx.TableData.Remove(i);
                                    }
                                    if (ctx.PendingClosures.ContainsKey(i))
                                    {
                                        arg = ctx.PendingClosures[i];
                                        ctx.PendingClosures.Remove(i);
                                    }
                                    args.Add(arg);
                                }
                            }
                            else if (b == 0)
                            {
                                string arg = GetExpression(ctx, a + 1);
                                if (arg != GenerateRegisterName(a + 1, func.Id))
                                    args.Add(arg);
                            }
                            ctx.SelfInformation = null;
                        }
                        else
                        {
                            funcExpr = GetExpression(ctx, a);
                            if (b > 1)
                            {
                                for (int i = a + 1; i <= a + b - 1; i++)
                                {
                                    string arg = GetExpression(ctx, i);
                                    if (ctx.TableData.ContainsKey(i))
                                    {
                                        arg = BuildTableExpression(ctx, i, ctx.IndentationLevel);
                                        ctx.TableData.Remove(i);
                                    }
                                    if (ctx.PendingClosures.ContainsKey(i))
                                    {
                                        arg = ctx.PendingClosures[i];
                                        ctx.PendingClosures.Remove(i);
                                    }
                                    args.Add(arg);
                                }
                            }
                            else if (b == 0)
                            {
                                string arg = GetExpression(ctx, a + 1);
                                if (arg != GenerateRegisterName(a + 1, func.Id))
                                    args.Add(arg);
                            }
                        }

                        string call = $"{funcExpr}({string.Join(", ", args)})";

                        if (c == 0)
                            SetExpression(ctx, a, call);
                        else if (c == 1)
                            OutputLine(ctx, call);
                        else if (c == 2)
                        {
                            string regName = GetRegisterName(ctx, a);
                            if (!ctx.DeclaredRegisters.Contains(a))
                            {
                                ctx.DeclaredRegisters.Add(a);
                                OutputLine(ctx, $"local {regName} = {call}");
                            }
                            else
                                OutputLine(ctx, $"{regName} = {call}");
                            SetExpression(ctx, a, regName);
                            ctx.RegisterNames[a] = regName;
                        }
                        else
                        {
                            var returns = new List<string>();
                            for (int i = a; i <= a + c - 2; i++)
                            {
                                string regName = GetRegisterName(ctx, i);
                                returns.Add(regName);
                                ctx.DeclaredRegisters.Add(i);
                                SetExpression(ctx, i, regName);
                                ctx.RegisterNames[i] = regName;
                            }
                            OutputLine(ctx, $"local {string.Join(", ", returns)} = {call}");
                        }
                    }
                    break;

                case OpCode.TAILCALL:
                    {
                        string funcExpr = GetExpression(ctx, a);
                        var tailArgs = new List<string>();
                        if (b > 1)
                        {
                            for (int i = a + 1; i <= a + b - 1; i++)
                                tailArgs.Add(GetExpression(ctx, i));
                        }
                        OutputLine(ctx, $"return {funcExpr}({string.Join(", ", tailArgs)})");
                    }
                    break;

                case OpCode.RETURN:
                    if (b == 1)
                        OutputLine(ctx, "return");
                    else if (b == 2)
                        OutputLine(ctx, $"return {GetExpression(ctx, a)}");
                    else
                    {
                        var returns = new List<string>();
                        for (int i = a; i <= a + b - 2; i++)
                            returns.Add(GetExpression(ctx, i));
                        OutputLine(ctx, $"return {string.Join(", ", returns)}");
                    }
                    break;

                case OpCode.FORLOOP:
                    break;

                case OpCode.FORPREP:
                    {
                        string loopVar = GetRegisterName(ctx, a + 3);
                        OutputLine(ctx, $"for {loopVar} = {GetExpression(ctx, a)}, {GetExpression(ctx, a + 1)}, {GetExpression(ctx, a + 2)} do");
                        ctx.IndentationLevel++;
                        ctx.DeclaredRegisters.Add(a + 3);
                    }
                    break;

                case OpCode.TFORLOOP:
                    {
                        var vars = new List<string>();
                        for (int i = a + 3; i <= a + 2 + c; i++)
                        {
                            vars.Add(GetRegisterName(ctx, i));
                            ctx.DeclaredRegisters.Add(i);
                        }
                        OutputLine(ctx, $"for {string.Join(", ", vars)} in {GetExpression(ctx, a)} do");
                        ctx.IndentationLevel++;
                    }
                    break;

                case OpCode.SETLIST:
                    if (ctx.TableData.TryGetValue(a, out var tableInfo2))
                    {
                        for (int i = 1; i <= b; i++)
                            tableInfo2.ArrayEntries.Add(GetExpression(ctx, a + i));
                    }
                    break;

                case OpCode.CLOSURE:
                    {
                        var proto = func.Children[bx];
                        var parameters = new List<string>();
                        for (int i = 0; i < proto.ParameterCount; i++)
                            parameters.Add(GenerateRegisterName(i, proto.Id));
                        if (proto.VarargFlag != 0)
                            parameters.Add("...");

                        if (CanInlineFunction(ctx, a))
                        {
                            string inline = ReconstructInline(ctx, proto, ctx.IndentationLevel);
                            ctx.PendingClosures[a] = inline;
                            SetExpression(ctx, a, inline);
                        }
                        else
                        {
                            var nextIns = pc + 1 < instructions.Count ? instructions[pc + 1] : null;
                            bool namedFunction = nextIns?.Opcode == (int)OpCode.SETGLOBAL && nextIns.A == a;
                            string? funcName = namedFunction ? (string?)func.Constants[nextIns.Bx].Value : null;

                            if (funcName != null && !IsValidIdentifier(funcName))
                            {
                                funcName = null;
                                namedFunction = false;
                            }

                            if (namedFunction)
                                OutputLine(ctx, $"function {funcName}({string.Join(", ", parameters)})");
                            else
                            {
                                OutputLine(ctx, $"local {GetRegisterName(ctx, a)} = function({string.Join(", ", parameters)})");
                                ctx.DeclaredRegisters.Add(a);
                            }

                            OutputLine(ctx, $"  -- [{proto.StartLine}, {proto.EndLine}] func_id: {proto.Id}");

                            var childCtx = CreateContext(proto, ctx);
                            childCtx.IndentationLevel = ctx.IndentationLevel + 1;
                            ReconstructFunction(childCtx, proto);

                            foreach (var line in childCtx.OutputLines)
                                ctx.OutputLines.Add(line);

                            OutputLine(ctx, "end");
                            SetExpression(ctx, a, GetRegisterName(ctx, a));

                            if (namedFunction)
                                pc++;
                        }
                        pc += proto.UpvalueCount;
                    }
                    break;

                case OpCode.CLOSE:
                    break;

                case OpCode.VARARG:
                    if (b == 0)
                        SetExpression(ctx, a, "...");
                    else
                    {
                        var varargs = new List<string>();
                        for (int i = a; i <= a + b - 2; i++)
                        {
                            varargs.Add(GetRegisterName(ctx, i));
                            ctx.DeclaredRegisters.Add(i);
                        }
                        OutputLine(ctx, $"local {string.Join(", ", varargs)} = ...");
                    }
                    break;

                default:
                    OutputLine(ctx, $"-- UNSUPPORTED: {LuaBytecodeDecompiler.InstructionNames.GetName(op)}");
                    break;
            }

            pc++;
        }
    }

    private static void OutputLine(ReconstructionContext ctx, string line) =>
        ctx.OutputLines.Add(new string(' ', ctx.IndentationLevel * 4) + line);

    #endregion

    #region Nested Types

    public class BytecodeProcessor : LuaBytecodeDecompiler.BytecodeProcessor
    {
        public BytecodeProcessor(byte[] data) : base(data) { }
    }

    public class LuaFunction : LuaBytecodeDecompiler.LuaFunction { }
    public class InstructionData : LuaBytecodeDecompiler.InstructionData { }
    public class ConstantData : LuaBytecodeDecompiler.ConstantData { }

    #endregion
}

#endregion

#region Deobfuscation Context

public class DeobfuscationContext
{
    public List<string> Logs { get; } = new();
    public List<ProtoStep> ProtoFormat { get; set; } = new();
    public Dictionary<int, ProtoStep> ConstantFormat { get; set; } = new();
    public int ConstantKey { get; set; } = 0x42;
    
    public void LogInfo(string msg) { var logMsg = $"[ℹ️] {DateTime.Now:HH:mm:ss} - {msg}"; Logs.Add(logMsg); Console.WriteLine(logMsg); }
    public void LogSuccess(string msg) { var logMsg = $"[✅] {DateTime.Now:HH:mm:ss} - {msg}"; Logs.Add(logMsg); Console.WriteLine(logMsg); }
    public void LogWarning(string msg) { var logMsg = $"[⚠️] {DateTime.Now:HH:mm:ss} - {msg}"; Logs.Add(logMsg); Console.WriteLine(logMsg); }
    public void LogError(string msg) { var logMsg = $"[❌] {DateTime.Now:HH:mm:ss} - {msg}"; Logs.Add(logMsg); Console.WriteLine(logMsg); }
}

#endregion

#region Ultimate Deobfuscator

public class UltimateDeobfuscator
{
    private readonly DeobfuscationContext _ctx = new();
    
    public async Task Devirtualize(string inputPath, string outputPath, bool prettyPrint, bool useInternalDecompiler, bool keepBytecode)
    {
        _ctx.LogInfo("=== DÉSOBFUSCATION ULTIME MOONSEC V3 ===");
        _ctx.LogInfo($"📁 Entrée: {inputPath}");
        _ctx.LogInfo($"📁 Sortie: {outputPath}");
        string? tempBytecodePath = null;
        
        try
        {
            var code = await File.ReadAllTextAsync(inputPath, Encoding.UTF8);
            _ctx.LogInfo($"📄 Script original: {code.Length} caractères");
            
            var extractor = new PayloadExtractor(_ctx);
            var payload = extractor.Extract(code);
            if (payload == null) { _ctx.LogError("❌ Impossible d'extraire le payload"); return; }
            _ctx.LogInfo($"📦 Payload extrait: {payload.Length} caractères");
            
            var (decoded, key, success) = XORDecoder.TryDecode(payload);
            if (!success || decoded == null) { _ctx.LogError("❌ Échec décodage XOR"); return; }
            _ctx.LogSuccess($"🔓 XOR décodé avec clé 0x{key:X2}");
            
            if (!XORDecoder.IsLuaBytecode(decoded)) _ctx.LogWarning("⚠️ Données non valides ?");
            else _ctx.LogSuccess($"✅ Bytecode Lua 5.1 valide ({decoded.Length} octets)");
            
            _ctx.ProtoFormat = new List<ProtoStep> { 
                ProtoStep.STRING_CONSTANT, 
                ProtoStep.NUMBER_CONSTANT, 
                ProtoStep.BOOLEAN_CONSTANT, 
                ProtoStep.CONSTANTS, 
                ProtoStep.INSTRUCTIONS, 
                ProtoStep.NUMPARAMS, 
                ProtoStep.FUNCTIONS 
            };
            
            _ctx.ConstantFormat = new Dictionary<int, ProtoStep> { 
                { 1, ProtoStep.STRING_CONSTANT }, 
                { 3, ProtoStep.NUMBER_CONSTANT }, 
                { 4, ProtoStep.BOOLEAN_CONSTANT } 
            };
            
            var deserializer = new Deserializer(decoded, _ctx);
            var function = deserializer.ReadFunction();
            function.Name = "main";
            _ctx.LogInfo($"📊 Instructions: {function.Instructions.Count}, Constantes: {function.Constants.Count}, Fonctions: {function.Functions.Count}");
            
            var deobfuscator = new BytecodeDeobfuscator(function, _ctx);
            var deobfuscated = deobfuscator.Deobfuscate();
            
            tempBytecodePath = Path.Combine(Path.GetTempPath(), $"deobf_{Guid.NewGuid():N}.luac");
            using (var ms = new MemoryStream()) { ms.Write(decoded, 0, decoded.Length); await File.WriteAllBytesAsync(tempBytecodePath, ms.ToArray()); }
            _ctx.LogInfo($"💾 Bytecode temporaire: {tempBytecodePath}");
            
            if (useInternalDecompiler)
            {
                _ctx.LogInfo("🔨 Décompilation avec moteur interne...");
                var decompiled = LuaBytecodeDecompiler.Decompile(decoded);
                await File.WriteAllTextAsync(outputPath, decompiled, Encoding.UTF8);
                _ctx.LogSuccess($"✅ Source décompilé (interne): {outputPath}");
            }
            else
            {
                _ctx.LogInfo("🔨 Reconstruction du code source...");
                var reconstructor = new LuaSourceReconstructor(deobfuscated, prettyPrint);
                var reconstructed = reconstructor.Reconstruct();
                
                var decompiler = new UnluacDecompiler(_ctx);
                if (await decompiler.DownloadUnluacIfNeeded())
                {
                    await decompiler.Decompile(tempBytecodePath, outputPath);
                }
                else
                {
                    await File.WriteAllTextAsync(outputPath, reconstructed, Encoding.UTF8);
                    _ctx.LogSuccess($"✅ Source reconstruit: {outputPath}");
                }
            }
            
            _ctx.LogSuccess($"\n🎉 SUCCÈS !");
        }
        catch (Exception ex)
        {
            _ctx.LogError($"❌ ERREUR FATALE: {ex.Message}");
            _ctx.LogError(ex.StackTrace ?? "");
        }
        finally
        {
            if (!keepBytecode && tempBytecodePath != null && File.Exists(tempBytecodePath))
                try { File.Delete(tempBytecodePath); } catch { }
        }
    }
}

#endregion