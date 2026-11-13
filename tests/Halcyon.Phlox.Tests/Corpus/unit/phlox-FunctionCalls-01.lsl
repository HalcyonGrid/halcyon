
                    integer f(integer i, string b, float c) { return 1; }
                    integer g(float f) { return 1; }
                    h(integer i) {}
                    
                    test() {
                        integer i = f(5, "d", 1);
                        g((float)"1.1");

                        h(i);                        
                    }
                    default { state_entry() {} }
                    