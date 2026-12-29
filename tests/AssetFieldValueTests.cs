using System;

namespace CS2MCP
{
    public static class AssetFieldValueTests
    {
        private enum Goods { NoResource, Food, Software }

        public static int Run()
        {
            int checks = 0;
            Action<Type, object, object> accepts = (type, raw, expected) =>
            {
                object value;
                string error;
                if (!AssetFieldValue.TryConvert(type, raw, out value, out error) || !Equals(value, expected))
                    throw new Exception($"{type.Name} {raw}: expected {expected}, got {value} ({error})");
                checks++;
            };
            Action<Type, object> refuses = (type, raw) =>
            {
                object value;
                string error;
                if (AssetFieldValue.TryConvert(type, raw, out value, out error) || string.IsNullOrEmpty(error))
                    throw new Exception($"{type.Name} must refuse {raw}");
                checks++;
            };
            accepts(typeof(int), 120L, 120);
            accepts(typeof(int), 40.0, 40);
            accepts(typeof(int), -1L, -1);
            accepts(typeof(uint), 4000000000L, 4000000000u);
            accepts(typeof(byte), 5L, (byte)5);
            accepts(typeof(float), 6L, 6f);
            accepts(typeof(float), 1.5, 1.5f);
            accepts(typeof(bool), true, true);
            accepts(typeof(string), null, null);
            accepts(typeof(Goods), "software", Goods.Software);
            refuses(typeof(int), 1.5);
            refuses(typeof(int), "120");
            refuses(typeof(int), null);
            refuses(typeof(int), 3000000000L);
            refuses(typeof(uint), -1L);
            refuses(typeof(byte), 256L);
            refuses(typeof(float), double.NaN);
            refuses(typeof(float), 1e300);
            refuses(typeof(bool), 1L);
            refuses(typeof(string), 1L);
            refuses(typeof(Goods), "2");
            refuses(typeof(Goods), 2L);
            refuses(typeof(Goods[]), "Food");
            refuses(typeof(Goods[]), new object[] { "Food", "Gold" });
            refuses(typeof(DateTime), 1L);

            object list;
            string message;
            if (!AssetFieldValue.TryConvert(typeof(Goods[]), new object[] { "Food", "Software" }, out list, out message)
                || ((Goods[])list).Length != 2 || ((Goods[])list)[1] != Goods.Software)
                throw new Exception("a list of names must convert");
            checks++;
            if (!AssetFieldValue.TryConvert(typeof(Goods[]), null, out list, out message) || ((Goods[])list).Length != 0)
                throw new Exception("null must clear a list");
            checks++;
            return checks;
        }
    }
}
