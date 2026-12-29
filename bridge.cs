using System.Runtime.InteropServices;
using System.Reflection;
using System.Collections.Generic;
using System;
using MessagePack;
using System.IO;
using System.Linq;
using Microsoft.Web.WebView2.Core;
using System.GACManagedAccess;
using System.Threading.Tasks;

namespace wion
{
    [ClassInterface(ClassInterfaceType.AutoDual)]
    [ComVisible(true)]
    public class BridgeRemoteObject
    {
        Dictionary<Guid, object> objectinstances = new Dictionary<Guid, object>();
        Dictionary<string, Assembly> loaded_assemblies = new Dictionary<string, Assembly>();
        static string MainWindowGuid = Guid.NewGuid().ToString("X").ToUpper();
        public BridgeRemoteObject()
        {
            objectinstances.Add(Guid.Parse(MainWindowGuid), Program.mainform);
        }
        public string[] Arguments
        {
            get
            {
                return Environment.GetCommandLineArgs();
            }
        }
        public string GetMainWindowID()
        {
            return BridgeRemoteObject.MainWindowGuid;
        }
        public void SetFormTitle(string title)
        {
            Program.mainform.Text = title;
        }
        public int MainformWidth
        {
            get { return Program.mainform.Width; }
            set { Program.mainform.Width = value; }
        }
        public int MainformHeight
        {
            get { return Program.mainform.Height; }
            set { Program.mainform.Height = value; }
        }
        public async Task<string> InvokeStatic(string assname, string classname, string methodname, object[] paras, bool asobject = false)
        {
            Type t;
            if (assname == null)
            {
                t = Type.GetType(classname);
            }
            else
            {
                if (!loaded_assemblies.ContainsKey(assname))
                {
                    return new ResultValue($"Assembly {assname} not loaded.").Msgpack;
                }
                t = loaded_assemblies[assname].GetType(classname);
            }
            if (t == null)
                return new ResultValue($"Class {classname} not found.").Msgpack;

            var realparas = paras.Select(
                p =>
                {
                    if (p is null)
                    {
                        return p;
                    }

                    if (Guid.TryParse(p.ToString(), out Guid guid))
                    {
                        return objectinstances[guid];
                    }

                    if (p.GetType().IsArray)
                    {
                        object[] originalArray = (p as object[]).Select(o => Guid.TryParse(o.ToString(), out Guid g) && objectinstances.TryGetValue(g, out object val) ? val : o).ToArray();
                        IEnumerable<Type> types = originalArray.Select(o => o is null ? typeof(object) : o.GetType()).Distinct();
                        if (types.Count() != 1)
                        {
                            return originalArray;
                        }

                        Array temp = Array.CreateInstance(types.First(), originalArray.Length);
                        Array.Copy(originalArray, temp, originalArray.Length);
                        return temp;
                    }
                    return p;
                }
            )
            .ToArray();
            var realtypes = new Type[realparas.Length];
            var mths = t.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(mi => mi.Name == methodname && mi.GetParameters().Length == paras.Length);
            MethodInfo m = null;
            foreach (var mth in mths)
            {
                var mthparas = mth.GetParameters();
                if (mthparas.Length != paras.Length)
                    continue;
                bool paramatch = true;
                for (var i = 0; i < paras.Length; i++)
                {
                    var expectedType = mthparas[i].ParameterType;
                    if (expectedType.IsByRef)
                        expectedType = expectedType.GetElementType();

                    var actualValue = realparas[i];

                    if (actualValue == null)
                        continue;

                    var actualType = actualValue.GetType();

                    if (expectedType.IsAssignableFrom(actualType))
                        continue;

                    // Attempt enum conversion
                    if (expectedType.IsEnum)
                    {
                        try
                        {
                            object enumValue;
                            if (actualType == typeof(string))
                                enumValue = Enum.Parse(expectedType, actualValue.ToString());
                            else
                                enumValue = Enum.ToObject(expectedType, actualValue);

                            realparas[i] = enumValue;
                            continue;
                        }
                        catch
                        {
                            paramatch = false;
                            break;
                        }
                    }

                    paramatch = false;
                    break;
                }
                if (paramatch)
                {
                    m = mth;
                    break;
                }
            }
            if (m == null)
                return new ResultValue($"Static method {methodname} not found.").Msgpack;
            try
            {
                var res = m.Invoke(null, realparas);

                if (res is Task task)
                {
                    await task;
                    var taskType = task.GetType();
                    if (taskType.IsGenericType && taskType.GetGenericTypeDefinition() == typeof(Task<>))
                    {
                        var resultProperty = taskType.GetProperty("Result");
                        res = resultProperty.GetValue(task);
                    }
                    else
                    {
                        res = null;
                    }
                }

                foreach (ParameterInfo outParam in m.GetParameters().Where(p => p.ParameterType.IsByRef))
                {
                    if (!Guid.TryParse(Convert.ToString(paras[outParam.Position]), out Guid guid))
                    {
                        throw new Exception("Out paramteter must be a Guid");
                    }
                    if (!objectinstances.ContainsKey(guid))
                    {
                        throw new Exception("Out paramteter object not found");
                    }
                    objectinstances[guid] = realparas[outParam.Position];
                }

                string retval = "";
                var msgpackable = true;
                try { retval = new ResultValue { value = res, error = false }.Msgpack; }
                catch (Exception)
                {
                    msgpackable = false;
                }
                if (!msgpackable || asobject)
                {
                    var uuid = Guid.NewGuid();
                    objectinstances.Add(uuid, res);
                    retval = new ResultValue { error = false, value = uuid.ToString("X").ToUpper() }.Msgpack;
                }
                return retval;
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
        public object CreateObject(string assname, string classname, object[] paras)
        {
            var uuid = Guid.NewGuid();
            Type t;
            if (assname == null)
            {
                t = Type.GetType(classname);
            }
            else
            {
                if (!loaded_assemblies.ContainsKey(assname))
                {
                    return new ResultValue($"Assembly {assname} not loaded.").Msgpack;
                }
                t = loaded_assemblies[assname].GetType(classname);
            }
            if (t == null)
                return new ResultValue($"Class {classname} not found.").Msgpack;
            var realparas = paras.Select(x => { Guid g = Guid.Empty; if (x == null) return x; return Guid.TryParse(x.ToString(), out g) ? objectinstances[g] : x; }).ToArray();
            var realtypes = new Type[realparas.Length];
            var mths = t.GetConstructors().Where(mi => mi.GetParameters().Length == paras.Length);
            ConstructorInfo constr = null;
            foreach (var mth in mths)
            {
                var mthparas = mth.GetParameters();
                bool paramatch = true;
                for (var i = 0; i < paras.Length; i++)
                {
                    if (paras[i] == null || mthparas[i].ParameterType.IsAssignableFrom(realparas[i].GetType()))
                        continue;
                    paramatch = false;
                    break;
                }
                if (paramatch)
                {
                    constr = mth;
                    break;
                }
            }
            if (constr == null)
                return new ResultValue("Constructor not found for given parameters.").Msgpack;
            try
            {
                object instance = constr.Invoke(realparas);
                objectinstances.Add(uuid, instance);
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
            // return objectinstances[objectname];
            return new ResultValue { error = false, value = uuid.ToString("X").ToUpper() }.Msgpack;
        }
        public async Task<string> InvokeObject(string objectname, string methodname, object[] paras, bool asobject = false)
        {
            try
            {
                var objectkey = Guid.Empty;
                var r = Guid.TryParse(objectname, out objectkey);
                if (!r || !objectinstances.ContainsKey(objectkey))
                    return new ResultValue($"Object {objectname} does not exists.").Msgpack;
                var obj = objectinstances[objectkey];
                if (obj == null)
                {
                    objectinstances.Remove(objectkey);
                    return new ResultValue($"Object {objectname} is null.").Msgpack;
                }
                var t = obj.GetType();
                var realparas = paras.Select(
                    p =>
                    {
                        if (p is null)
                        {
                            return p;
                        }

                        if (Guid.TryParse(p.ToString(), out Guid guid))
                        {
                            if (objectinstances[guid] == null)
                            {
                                objectinstances.Remove(guid);
                                return new ResultValue($"Object {guid} is null.").Msgpack;
                            }
                            return objectinstances[guid];
                        }

                        if (p.GetType().IsArray)
                        {
                            object[] originalArray = (p as object[]).Select(o => Guid.TryParse(o.ToString(), out Guid g) && objectinstances.TryGetValue(g, out object val) ? val : o).ToArray();
                            IEnumerable<Type> types = originalArray.Select(o => o is null ? typeof(object) : o.GetType()).Distinct();
                            if (types.Count() != 1)
                            {
                                return originalArray;
                            }

                            Array temp = Array.CreateInstance(types.First(), originalArray.Length);
                            Array.Copy(originalArray, temp, originalArray.Length);
                            return temp;
                        }
                        return p;
                    }
                )
                .ToArray();
                var realtypes = new Type[realparas.Length];
                var mths = t.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(mi => mi.Name == methodname && mi.GetParameters().Length == paras.Length);
                MethodInfo m = null;
                foreach (var mth in mths)
                {
                    var mthparas = mth.GetParameters();
                    if (mthparas.Length != paras.Length)
                        continue;
                    bool paramatch = true;
                    for (var i = 0; i < paras.Length; i++)
                    {
                        var expectedType = mthparas[i].ParameterType;
                        if (expectedType.IsByRef)
                            expectedType = expectedType.GetElementType();
                        if(expectedType == null)
                        {
                            paramatch = false;
                            break;
                        }
                        var actualValue = realparas[i];

                        if (actualValue == null)
                            continue;

                        var actualType = actualValue.GetType();

                        if (expectedType.IsAssignableFrom(actualType))
                            continue;

                        // Attempt enum conversion
                        if (expectedType.IsEnum)
                        {
                            try
                            {
                                object enumValue;
                                if (actualType == typeof(string))
                                    enumValue = Enum.Parse(expectedType, actualValue.ToString());
                                else
                                    enumValue = Enum.ToObject(expectedType, actualValue);

                                realparas[i] = enumValue;
                                continue;
                            }
                            catch
                            {
                                paramatch = false;
                                break;
                            }
                        }

                        paramatch = false;
                        break;
                    }
                    if (paramatch)
                    {
                        m = mth;
                        break;
                    }
                }
                if (m == null)
                    return new ResultValue($"Method {methodname} not found.").Msgpack;
                try
                {
                    var res = m.Invoke(obj, realparas);

                    if (res is Task task)
                    {
                        await task;
                        var taskType = task.GetType();
                        if (taskType.IsGenericType && taskType.GetGenericTypeDefinition() == typeof(Task<>))
                        {
                            var resultProperty = taskType.GetProperty("Result");
                            res = resultProperty.GetValue(task);
                        }
                        else
                        {
                            res = null;
                        }
                    }

                    foreach (ParameterInfo outParam in m.GetParameters().Where(p => p.ParameterType.IsByRef))
                    {
                        if (!Guid.TryParse(Convert.ToString(paras[outParam.Position]), out Guid guid))
                        {
                            throw new Exception("Out paramteter must be a Guid");
                        }
                        if (!objectinstances.ContainsKey(guid))
                        {
                            throw new Exception("Out paramteter object not found");
                        }
                        if (realparas[outParam.Position] == null)
                        {
                            objectinstances.Remove(guid);
                        Console.WriteLine(
                            $"{outParam.Name}: " +
                            (realparas[outParam.Position] == null ? "<null>" : realparas[outParam.Position].GetType().FullName));
                        } else {
                            objectinstances[guid] = realparas[outParam.Position];
                        }

                    }
                    string retval = "";
                    var msgpackable = true;
                    try { retval = new ResultValue { value = res, error = false }.Msgpack; }
                    catch (Exception)
                    {
                        msgpackable = false;
                    }
                    if (!msgpackable || asobject)
                    {
                        var uuid = Guid.NewGuid();
                        objectinstances.Add(uuid, res);
                        retval = new ResultValue { error = false, value = uuid.ToString("X").ToUpper() }.Msgpack;
                    }
                    return retval;
                }
                catch (Exception ex)
                {
                    if (ex.InnerException != null)
                        return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                    return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
                }
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
        public string GetObjectProperty(string assname, string objectname, string propname, bool asobject = false)
        {
            try
            {
                var objectkey = Guid.Empty;
                var r = Guid.TryParse(objectname, out objectkey);
                Type t = null;
                object obj = null;
                var bindingflags = BindingFlags.Public | BindingFlags.Instance;
                if (!r)
                {
                    bindingflags = BindingFlags.Public | BindingFlags.Static;
                    if (assname == null)
                    {
                        t = Type.GetType(objectname);
                    }
                    else
                    {
                        if (!loaded_assemblies.ContainsKey(assname))
                        {
                            return new ResultValue($"Assembly {assname} not loaded.").Msgpack;
                        }
                        t = loaded_assemblies[assname].GetType(objectname);
                    }
                    if (t == null)
                        return new ResultValue($"Class {objectname} not found.").Msgpack;
                    obj = t; // for static property, obj is not null but t itself, to unify the code later.
                }
                else
                {
                    if (!objectinstances.ContainsKey(objectkey))
                        return new ResultValue($"Object {objectname} does not exists.").Msgpack;
                    obj = objectinstances[objectkey];
                    t = obj.GetType();
                }
                PropertyInfo p = null;
                FieldInfo f = null;
                try
                {
                    p = t.GetProperty(propname, bindingflags);
                }
                catch (Exception ex)
                {
                    return new ResultValue(ex).Msgpack;
                }
                if (p == null)
                {
                    try
                    {
                        f = t.GetField(propname, bindingflags);
                    }
                    catch (Exception ex)
                    {
                        if (ex.InnerException != null)
                            return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                        return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
                    }
                }
                try
                {
                    object res;
                    res = (p != null) ? p.GetValue(obj) : f.GetValue(obj);
                    string retval = "";
                    var msgpackable = true;
                    try { retval = new ResultValue { value = res, error = false }.Msgpack; }
                    catch (Exception)
                    {
                        msgpackable = false;
                    }
                    if (!msgpackable || asobject)
                    {
                        var uuid = Guid.NewGuid();
                        objectinstances.Add(uuid, res);
                        retval = new ResultValue { error = false, value = uuid.ToString("X").ToUpper() }.Msgpack;
                    }
                    return retval;
                }
                catch (Exception ex)
                {
                    if (ex.InnerException != null)
                        return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                    return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
                }
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
        public string SetObjectProperty(string assname, string objectname, string propname, object value)
        {
            var objectkey = Guid.Empty;
            var r = Guid.TryParse(objectname, out objectkey);
            Type t = null;
            object obj = null;
            var bindingflags = BindingFlags.Public | BindingFlags.Instance;
            if (!r)
            {
                bindingflags = BindingFlags.Public | BindingFlags.Static;
                if (assname == null)
                {
                    t = Type.GetType(objectname);
                }
                else
                {
                    if (!loaded_assemblies.ContainsKey(assname))
                    {
                        return new ResultValue($"Assembly {assname} not loaded.").Msgpack;
                    }
                    t = loaded_assemblies[assname].GetType(objectname);
                }
                if (t == null)
                    return new ResultValue($"Class {objectname} not found.").Msgpack;
            }
            else
            {
                if (!objectinstances.ContainsKey(objectkey))
                    return new ResultValue($"Object {objectname} does not exists.").Msgpack;
                obj = objectinstances[objectkey];
                t = obj.GetType();
            }
            PropertyInfo p = null;
            FieldInfo f = null;
            try
            {
                p = t.GetProperty(propname, bindingflags);
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
            if (p == null)
            {
                try
                {
                    f = t.GetField(propname, bindingflags);
                }
                catch (Exception ex)
                {
                    if (ex.InnerException != null)
                        return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                    return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
                }
            }
            var valuekey = Guid.Empty;
            try
            {
                r = Guid.TryParse((string)value, out valuekey);
            }
            catch (Exception)
            {
                r = false;
            }
            object valueobj = (r && objectinstances.ContainsKey(valuekey)) ? objectinstances[valuekey] : value;
            try
            {
                if (p != null)
                    p.SetValue(obj, valueobj);
                else
                    f.SetValue(obj, valueobj);
                return new ResultValue { value = "", error = false }.Msgpack;
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
        public string Remove(string objectname)
        {
            var objectkey = Guid.Empty;
            var r = Guid.TryParse(objectname, out objectkey);
            if (!r || !objectinstances.ContainsKey(objectkey))
                return new ResultValue($"Object {objectname} does not exists.").Msgpack;
            objectinstances.Remove(objectkey);
            return new ResultValue { error = false }.Msgpack;
        }
        public string LoadDll(string dllname)
        {
            try
            {
                Assembly ass;
                if (Array.IndexOf(Program.thisassy.GetManifestResourceNames(), dllname) > -1)
                {
                    System.IO.Stream stream = Program.thisassy.GetManifestResourceStream(dllname); //this return null of course
                    byte[] data = new byte[stream.Length];
                    stream.Read(data, 0, (int)stream.Length);
                    ass = Assembly.Load(data);
                }
                else if (!File.Exists(dllname))
                {
                    string dllDirectory = Path.GetDirectoryName(typeof(BridgeRemoteObject).Assembly.Location);
                    if (dllDirectory != null && File.Exists(Path.Combine(dllDirectory, dllname)))
                    {
                        ass = Assembly.LoadFile(Path.Combine(dllDirectory, dllname));
                    }
                    else
                    {

                        var gacpath = AssemblyCache.QueryAssemblyInfo(dllname);
                        if (gacpath != null)
                            ass = Assembly.LoadFile(gacpath);
                        else
                            return new ResultValue($"{dllname} does not exists.").Msgpack;
                    }
                }
                else
                {
                    ass = Assembly.LoadFile(dllname);
                }

                if (loaded_assemblies.ContainsKey(ass.FullName))
                {
                    loaded_assemblies[ass.FullName] = ass;
                }
                else
                {
                    loaded_assemblies.Add(ass.FullName, ass);
                }
                return new ResultValue { error = false, value = ass.FullName }.Msgpack;
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
        public string ReadResource(string name, string assname = null)
        {
            Assembly ass = (string.IsNullOrEmpty(assname) || !loaded_assemblies.ContainsKey(assname)) ? Program.thisassy : loaded_assemblies[assname];
            if (Array.IndexOf(ass.GetManifestResourceNames(), name) > -1)
            {
                System.IO.Stream stream = ass.GetManifestResourceStream(name); //this return null of course
                byte[] data = new byte[stream.Length];
                stream.Read(data, 0, (int)stream.Length);
                return new ResultValue { error = false, value = data }.Msgpack;
            }
            return new ResultValue($"{name} ressource not found").Msgpack;
        }
        public string ExtractResource(string name, string path, string assname = null)
        {
            Assembly ass = (string.IsNullOrEmpty(assname) || !loaded_assemblies.ContainsKey(assname)) ? Program.thisassy : loaded_assemblies[assname];
            if (Array.IndexOf(ass.GetManifestResourceNames(), name) > -1)
            {
                System.IO.Stream stream = ass.GetManifestResourceStream(name); //this return null of course
                byte[] data = new byte[stream.Length];
                stream.Read(data, 0, (int)stream.Length);
                try
                {
                    File.WriteAllBytes(path, data);
                }
                catch (Exception ex)
                {
                    if (ex.InnerException != null)
                        return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                    return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
                }
                return new ResultValue { error = false, value = data.Length }.Msgpack;
            }
            return new ResultValue($"{name} ressource not found").Msgpack;
        }

        public string CreateArray(string elementType, int size = 0)
        {
            try{
                var t = Type.GetType(elementType);
                if (t == null)
                    throw new Exception($"Type {elementType} does not exists.");

                var array = Array.CreateInstance(t, size);

                var newguid = Guid.NewGuid();

                objectinstances.Add(newguid, array);

                return new ResultValue { error = false, value = newguid.ToString("X").ToUpper() }.Msgpack;
                        }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
        public string EnumerableToArray(string objectName, string elementType)
        {
            try
            {
                if (objectName == null)
                    throw new ArgumentNullException(nameof(objectName));

                if (elementType == null)
                    throw new ArgumentNullException(nameof(elementType));

                var objectkey = Guid.Empty;
                var r = Guid.TryParse(objectName, out objectkey);
                Type t = null;
                object obj = null;

                t = Type.GetType(elementType);
                if (t == null)
                    throw new Exception($"Type {elementType} does not exists.");

                if (!objectinstances.ContainsKey(objectkey))
                    throw new Exception($"Object {objectName} does not exists.");
                obj = objectinstances[objectkey];

                MethodInfo castMethod = typeof(Enumerable).GetMethod(nameof(Enumerable.Cast)).MakeGenericMethod(t);
                MethodInfo toArrayMethod = typeof(Enumerable).GetMethod(nameof(Enumerable.ToArray)).MakeGenericMethod(t);

                object casted = castMethod.Invoke(null, new[] { obj });

                var result = toArrayMethod.Invoke(null, new[] { casted });

                Guid newguid = Guid.NewGuid();
                objectinstances.Add(newguid, result);

                return new ResultValue { error = false, value = newguid.ToString("X").ToUpper() }.Msgpack;

            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }

        public string ParseEnum(string typeName, string value)
        {
            try
            {
                var type = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType(typeName, false))
                    .FirstOrDefault(t => t != null);

                if (type == null)
                    throw new Exception($"Type not found : {typeName}");

                var result = Enum.Parse(type, value);

                Guid newguid = Guid.NewGuid();
                objectinstances.Add(newguid, result);

                return new ResultValue { error = false, value = newguid.ToString("X").ToUpper() }.Msgpack;
            }
            catch (Exception ex)
            {
                if (ex.InnerException != null)
                    return new ResultValue($"{ex.InnerException.Message}\n{ex.InnerException.StackTrace}").Msgpack;
                return new ResultValue($"{ex.Message}\n{ex.StackTrace}").Msgpack;
            }
        }
    }

    public class ResultValue
    {
        public bool error;
        public object value;
        public ResultValue()
        {
            error = false;
            value = "";
        }
        public ResultValue(object errmsg)
        {
            error = true;
            value = errmsg;
        }
        public string Msgpack
        {
            get
            {
                return Convert.ToBase64String(MessagePackSerializer.Serialize(this, MessagePack.Resolvers.ContractlessStandardResolver.Options));
            }
        }
    }
}
