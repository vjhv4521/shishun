using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Formatters.Binary;
using UnityEngine;

namespace SurvivalEngine
{
    /// <summary>
    /// Script to write a class to the disk, or to read a file containing class from the disk
    /// </summary>

    // 在原有序列化格式上增加临时文件和替换保护。
    [System.Serializable]
    public class SaveTool
    {
        //Load any file to a class, make sure the class is marked with [System.Serializable]
        public static T LoadFile<T>(string filename) where T : class
        {
            T data = null;
            string fullpath = Application.persistentDataPath + "/" + filename;
            if (IsValidFilename(filename) && File.Exists(fullpath))
            {
                FileStream file = null;
                try
                {
                    BinaryFormatter bf = new BinaryFormatter();
                    file = File.Open(fullpath, FileMode.Open);
                    data = (T)bf.Deserialize(file);
                    file.Close();
                }
                catch (System.Exception e) { Debug.Log("Error Loading Data " + e); if (file != null) file.Close(); }
            }
            return data;
        }

        //Save any class to a file, make sure the class is marked with [System.Serializable]
        // 兼容旧调用方式，将写盘异常转为日志。
        // filename（文件名）、data（业务数据）。
        public static void SaveFile<T>(string filename, T data) where T : class
        {
            if (!TrySaveFile(filename, data, out string error))
                Debug.LogError("Error Saving Data: " + error);
        }

        // Keep the existing save format, but never truncate the last good save before serialization succeeds.
        // 先完整写入独立临时文件，再替换旧档并留备份，首次保存则直接移动。
        // filename（文件名）、data（业务数据）、error（失败时返回的原因）。
        public static bool TrySaveFile<T>(string filename, T data, out string error) where T : class
        {
            error = null;
            if (!IsValidFilename(filename) || data == null)
            {
                error = "Invalid save filename or data.";
                return false;
            }
            string fullpath = Path.Combine(Application.persistentDataPath, filename); // 完整文件路径
            string temporary = fullpath + ".tmp-" + Guid.NewGuid().ToString("N"); // 临时文件
            try
            {
                Directory.CreateDirectory(Application.persistentDataPath);
                using (FileStream file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    BinaryFormatter bf = new BinaryFormatter();
                    bf.Serialize(file, data);
                    // 写入缓冲区落盘后再换名，异常中断时原文件仍可用。
                    file.Flush(true);
                }
                if (File.Exists(fullpath)) File.Replace(temporary, fullpath, fullpath + ".bak", true);
                else File.Move(temporary, fullpath);
                return true;
            }
            // 写入异常通过输出参数传回，调用者据此决定是否回滚。
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
            finally
            {
                // 替换或序列化中断时清理临时文件，保留原槽位和备份。
                if (File.Exists(temporary))
                {
                    try { File.Delete(temporary); }
                    // 清理失败不覆盖原先的写盘错误。
                    catch (IOException) { /* An abandoned temporary file must not turn a failed save into success. */ }
                    // 临时文件无法删除时保留原始错误。
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        public static void DeleteFile(string filename)
        {
            string fullpath = Application.persistentDataPath + "/" + filename;
            if (File.Exists(fullpath))
                File.Delete(fullpath);
        }

        //Return all save files
        public static List<string> GetAllSave(string extension = "")
        {
            List<string> saves = new List<string>();
            string[] files = Directory.GetFiles(Application.persistentDataPath);
            foreach (string file in files)
            {
                if (file.EndsWith(extension))
                {
                    string filename = Path.GetFileName(file);
                    if (!saves.Contains(filename))
                        saves.Add(filename);
                }
            }
            return saves;
        }

        public static bool DoesFileExist(string filename)
        {
            string fullpath = Application.persistentDataPath + "/" + filename;
            return IsValidFilename(filename) && File.Exists(fullpath);
        }

        public static bool IsValidFilename(string filename)
        {
            if (string.IsNullOrWhiteSpace(filename))
                return false; //Filename cant be blank

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                if (filename.Contains(c.ToString()))
                    return false; //Dont allow any special characters
            }
            return true;
        }
    }

}
